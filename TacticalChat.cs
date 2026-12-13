using Godot;
using System.Text.Json;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Logging;
using TacticalRequests.Core;

namespace TacticalRequests;

public sealed record TacticalPraise(ulong Recipient, int Line, VoiceChoice Voice, Guid Id);

public sealed class TacticalChatMessage : INetMessage
{
    public string Run { get; set; } = "";
    public string Text { get; set; } = "";
    public string Tag { get; set; } = "";
    public ulong Sender { get; set; }
    public int Sequence { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TacticalPraise? Praise { get; set; }
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;
    public void Serialize(PacketWriter writer)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this);
        if (bytes.Length > 4096) throw new InvalidDataException("Chat message too large");
        writer.WriteUShort((ushort)bytes.Length); writer.WriteBytes(bytes, bytes.Length);
    }
    public void Deserialize(PacketReader reader)
    {
        int count = reader.ReadUShort();
        if (count > 4096) throw new InvalidDataException("Chat message too large");
        var bytes = new byte[count];
        for (int index = 0; index < count; index++) bytes[index] = reader.ReadByte();
        var message = JsonSerializer.Deserialize<TacticalChatMessage>(bytes) ?? throw new InvalidDataException("Missing chat message");
        Run = message.Run; Text = message.Text; Tag = message.Tag; Sender = message.Sender; Sequence = message.Sequence;
        Praise = message.Praise;
    }
}

internal sealed class TacticalChat
{
    private const string VisibilityPath = "user://tactical_requests_chat_visible.json";
    private const string ButtonPositionPath = "user://tactical_requests_chat_button_position.json";
    private const string PanelPositionPath = "user://tactical_requests_chat_panel_position.json";
    private readonly ChatPlacement panelPlacement;
    private readonly ChatPlacement buttonPlacement;
    internal static TacticalChat? Active;
    private readonly Control root;
    private readonly PanelContainer panel;
    private readonly Button toggle;
    private readonly VBoxContainer messages;
    private readonly ScrollContainer scroll;
    private readonly LineEdit input;
    private readonly CheckButton associate;
    private readonly Label peek;
    private readonly AudioStreamPlayer audio;
    private readonly HBoxContainer pending = new();
    private readonly Label pendingText = new() { CustomMinimumSize = new Vector2(300, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
    private readonly Control composeArea;
    private readonly HashSet<string> events = new();
    private bool expanded;
    private bool followNewest = true;
    private bool newerMessagesPending;
    private Key openingKey;
    private readonly RequestVoice voice;
    internal void SetFont(Font font, int size)
    {
        root.Theme!.DefaultFont = font;
        pending.Theme ??= new Theme(); pending.Theme.DefaultFont = font; pending.Theme.DefaultFontSize = size;
    }
    private readonly Dictionary<string, AudioStreamWav> noticeSounds = new();
    private void PlayIncoming(string cue)
    {
        if (Now - lastSound < 0.4) return;
        lastSound = Now;
        if (!noticeSounds.TryGetValue(cue, out var stream))
        {
            byte[] pcm = cue.StartsWith("reply.") && Enum.TryParse<Reply>(cue[6..], out var reply) ? ReplyMusic.Create(reply) : ReplyMusic.CreateChat();
            noticeSounds[cue] = stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = ReplyMusic.SampleRate, Data = pcm };
        }
        audio.Stream = stream; audio.Play();
    }
    internal void SetPending(string text, Color color, IEnumerable<(string Text, Action Action, bool Disabled)> actions)
    {
        pending.Theme ??= new Theme { DefaultFontSize = 28 };
        foreach (var child in pending.GetChildren().OfType<Button>()) { pending.RemoveChild(child); child.QueueFree(); }
        pendingText.Text = text; pendingText.TooltipText = text; pendingText.Modulate = color;
        pending.Visible = text.Length > 0;
        foreach (var action in actions)
        { var button = new Button { Text = action.Text, Disabled = action.Disabled }; pending.AddChild(button); button.Pressed += action.Action; }
    }
    internal void Publish(string key, ulong sender, string text, SpokenRequest? speech = null, bool sound = true)
    {
        Tick();
        if (!events.Add(key)) return;
        if (events.Count > 512) events.Remove(events.First());
        AddMessage(new TacticalChatMessage { Sender = sender, Text = text, Tag = "请求", Run = run });
        bool incoming = sender != net?.NetId;
        if (speech is { } message && (incoming || net?.Type is NetGameType.Host or NetGameType.Client))
        {
            string? providerName = message.Response == null && message.Provider is { } holder ? SpokenName(holder) : null;
            voice.EnqueueRequest(message, SpokenName(sender), providerName, message.Voice.ResolveSlot(PlayerSlot(sender)));
            if (incoming && sound) PlayIncoming(message.Cue);
        }
    }
    internal bool TryPreviewVoice(int slot, Action<string?> result) => voice.TryPreview(slot, result);
    internal void StopVoicePreview() => voice.StopPreview();
    private readonly Dictionary<ulong, double> received = new();
    private readonly HashSet<(ulong Sender, Guid Id)> receivedPraise = new();
    private readonly List<TacticalChatMessage> history = new();
    private INetGameService? net;
    private string run = "";
    private object? runInstance;
    private int sequence, seen, unread;
    private double nextSend, peekUntil, lastSound = double.NegativeInfinity;
    private double Now => Time.GetTicksMsec() / 1000.0;
    internal static void Ensure(NGame game)
    {
        if (!game.HasNode("TacticalChat")) _ = new TacticalChat(game);
    }
    private TacticalChat(NGame game)
    {
        Active = this;
        var layer = new Control { Name = "TacticalChat", MouseFilter = Control.MouseFilterEnum.Ignore };
        game.AddChild(layer);
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        if (game.HoverTipsContainer is { } tips && tips.GetParent() == game) game.MoveChild(layer, tips.GetIndex());
        root = new Control { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, Theme = new Theme { DefaultFontSize = 20, DefaultFont = game.GetThemeDefaultFont() } }; layer.AddChild(root);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        panel = new PanelContainer { Name = "ChatPanel", Visible = LoadPanelVisibility(), CustomMinimumSize = new Vector2(760, 0) };
        panel.AddThemeStyleboxOverride("panel", WheelView.BoxStyle()); root.AddChild(panel);
        var body = new VBoxContainer(); panel.AddChild(body);
        var heading = new HBoxContainer(); body.AddChild(heading);
        var title = new Label { Text = "队伍交流", TooltipText = "按住鼠标左键拖动聊天框",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.Drag };
        heading.AddChild(title);
        panelPlacement = new ChatPlacement(panel, title, PanelPositionPath);
        var close = new Button { Text = "×", TooltipText = "关闭聊天窗口（Esc）", CustomMinimumSize = new Vector2(40, 32) };
        heading.AddChild(close); close.Pressed += Close;
        scroll = new ScrollContainer { CustomMinimumSize = new Vector2(420, 120), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        body.AddChild(scroll);
        messages = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; scroll.AddChild(messages);
        var bar = scroll.GetVScrollBar();
        bar.Changed += FollowTail;
        bar.ValueChanged += value =>
        {
            followNewest = value >= bar.MaxValue - bar.Page - 0.5;
            if (followNewest && newerMessagesPending) Callable.From(ShowPendingHistory).CallDeferred();
        };
        body.AddChild(pending); pending.AddChild(pendingText); pending.Visible = false;
        associate = new CheckButton { Text = "关联当前申请", TooltipText = "勾选后附带当前回应目标或需求" }; body.AddChild(associate);
        var compose = new HBoxContainer(); body.AddChild(compose);
        composeArea = compose; compose.Hide(); associate.Hide();
        input = new LineEdit { PlaceholderText = "输入消息，Enter 发送", MaxLength = 160,
            KeepEditingOnTextSubmit = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        compose.AddChild(input);
        var send = new Button { Text = "发送" }; compose.AddChild(send);
        send.Pressed += Send; input.TextSubmitted += _ => Send();
        peek = new Label { Visible = false, CustomMinimumSize = new Vector2(430, 0), TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore }; root.AddChild(peek);
        // Decide left clicks on release so a drag cannot also toggle the chat.
        toggle = new Button { Text = "聊天", ButtonMask = 0 };
        root.AddChild(toggle);
        toggle.Pressed += () => { if (expanded) Collapse(); else Open(); };
        buttonPlacement = new ChatPlacement(toggle, toggle, ButtonPositionPath,
            click: () => toggle.EmitSignal(BaseButton.SignalName.Pressed), afterDrag: () =>
            {
                if (!toggle.HasFocus()) return;
                if (expanded) { input.GrabFocus(); input.Edit(); }
                else toggle.ReleaseFocus();
            });
        audio = new AudioStreamPlayer { VolumeDb = -16, Stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = ReplyMusic.SampleRate, Data = ReplyMusic.CreateChat() } };
        layer.AddChild(audio);
        voice = new RequestVoice(layer);
        var timer = new Godot.Timer { WaitTime = 0.1, Autostart = true }; layer.AddChild(timer); timer.Timeout += Tick;
        layer.TreeExiting += () => { net?.UnregisterMessageHandler<TacticalChatMessage>(Receive); if (ReferenceEquals(Active, this)) Active = null; };
    }
    private void Open()
    {
        SetPanelVisibility(true);
        if (!expanded)
        {
            CombatPanel.Active?.SuspendForChat();
            expanded = true; composeArea.Show(); associate.Show(); unread = 0; Render();
        }
        root.Show();
        input.GrabFocus();
        input.Edit();
    }
    private static bool LoadPanelVisibility()
    {
        using var file = Godot.FileAccess.Open(VisibilityPath, Godot.FileAccess.ModeFlags.Read);
        return !bool.TryParse(file?.GetAsText(), out bool visible) || visible;
    }
    private void SetPanelVisibility(bool visible)
    {
        if (panel.Visible == visible) return;
        panel.Visible = visible;
        using var file = Godot.FileAccess.Open(VisibilityPath, Godot.FileAccess.ModeFlags.Write);
        file?.StoreString(visible ? "true" : "false");
        if (file?.GetError() != Error.Ok) GD.PushWarning("[TacticalRequests] Could not save chat window visibility.");
    }

    private void Collapse()
    {
        var focus = root.GetViewport().GuiGetFocusOwner();
        if (focus != null && (focus == toggle || panel.IsAncestorOf(focus))) focus.ReleaseFocus();
        expanded = false;
        composeArea.Hide();
        associate.Hide();
        if (panel.Visible) Render();
    }
    private void Close()
    {
        SetPanelVisibility(false);
        Collapse();
    }

    internal bool HandleChatKey(InputEventKey key)
    {
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code is not (Key.Enter or Key.KpEnter or Key.Escape)) return false;
        var viewport = root.GetViewport();
        if (openingKey == code && (!key.Pressed || key.Echo))
        {
            if (!key.Pressed) openingKey = Key.None;
            viewport.SetInputAsHandled();
            return true;
        }
        if (!key.Pressed || key.Echo || key.CtrlPressed || key.AltPressed || key.MetaPressed || key.ShiftPressed
            || MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance?.OpenModal != null
            || MegaCrit.Sts2.Core.Nodes.Screens.Overlays.NOverlayStack.Instance is { ScreenCount: > 0 } stack
                && stack.Peek() is MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu.NPauseMenu
            || NativeSlLoad.BlockInput || KeySettingsDialog.Active?.IsOpen == true || !CanShowChat()) return false;
        var focus = viewport.GuiGetFocusOwner();
        if (code == Key.Escape)
        {
            if (!panel.Visible || (focus == input && input.HasImeText())
                || (focus is LineEdit or TextEdit && focus != input) || CombatPanel.Active?.HasEscapePriority == true) return false;
            Close();
        }
        else
        {
            if (focus is LineEdit or TextEdit || (expanded && focus != null && panel.IsAncestorOf(focus))) return false;
            Open();
        }
        openingKey = code;
        viewport.SetInputAsHandled();
        return true;
    }

    private bool CanShowChat() => run.Length > 0 && net?.IsConnected == true
        && NGame.Instance?.GetInspectCardScreen().Visible != true && CombatPanel.Active?.WheelOpen != true;
    private void Tick()
    {
        var current = RunManager.Instance.NetService;
        var currentRun = RunManager.Instance.DebugOnlyGetState();
        string nextRun = currentRun?.Rng.Seed.ToString() ?? "";
        if (!ReferenceEquals(current, net) || nextRun != run || !ReferenceEquals(runInstance, currentRun))
        {
            runInstance = currentRun;
            net?.UnregisterMessageHandler<TacticalChatMessage>(Receive); net = current; run = nextRun;
            net?.RegisterMessageHandler<TacticalChatMessage>(Receive);
            sequence = seen = unread = 0; received.Clear(); events.Clear(); history.Clear(); openingKey = Key.None; Collapse(); audio.Stop(); voice.Clear(); peekUntil = 0;
            receivedPraise.Clear(); nextSend = 0;
        }
        root.Visible = CanShowChat();
        var size = root.GetViewportRect().Size;
        float width = Math.Min(820, Math.Max(520, size.X - 380));
        panel.CustomMinimumSize = new Vector2(width, 0);
        scroll.CustomMinimumSize = new Vector2(width - 32, expanded ? 180 : 68);
        panel.Size = new Vector2(width, 0);
        float defaultLeft = (size.X - width) / 2;
        panelPlacement.Layout(new Vector2(defaultLeft, Math.Max(100, size.Y - 240 - panel.Size.Y)));
        var label = expanded ? "精简" : unread == 0 ? "聊天" : $"聊天 ({unread})";
        if (toggle.Text != label) { toggle.Text = label; toggle.ResetSize(); }
        toggle.TooltipText = expanded ? "单击显示最近消息和回应，按住拖动按钮" : "单击或按 Enter 打开聊天，按住拖动按钮";
        buttonPlacement.Layout(new Vector2(defaultLeft - 100, size.Y - 240 - toggle.Size.Y));
        peek.Position = new Vector2(24, size.Y - 96);
        peek.Visible = false;
        associate.TooltipText = CombatPanel.Active?.ChatTag(true) ?? "事件/奖励";
    }
    private void Send()
    {
        if (net?.IsConnected != true || run.Length == 0 || string.IsNullOrWhiteSpace(input.Text)) return;
        if (Now < nextSend) { peek.Text = "发送较快，请稍候"; peek.Modulate = Colors.White; peekUntil = Now + 2; return; }
        var message = new TacticalChatMessage { Run = run, Text = input.Text, Tag = CombatPanel.Active?.ChatTag(associate.ButtonPressed) ?? "事件/奖励" };
        nextSend = Now + 0.7;
        if (net.Type != NetGameType.Client) Receive(message, net.NetId); else net.SendMessage(message);
        input.Text = ""; input.GrabFocus();
    }
    internal bool SendPraise(ulong recipient, int index)
    {
        Tick();
        if (net?.IsConnected != true || net.Type is not (NetGameType.Host or NetGameType.Client) || run.Length == 0
            || index < 0 || index >= PraiseLines.All.Count || recipient == 0 || recipient == net.NetId
            || !ChatPeers().Contains(recipient) || Now < nextSend) return false;
        var praise = new TacticalPraise(recipient, index, RequestVoice.Preference.Current, Guid.NewGuid());
        var message = new TacticalChatMessage { Run = run, Praise = praise, Tag = "夸赞", Text = PraiseText(praise) };
        nextSend = Now + 0.7;
        if (net.Type == NetGameType.Client) net.SendMessage(message);
        else Receive(message, net.NetId);
        return true;
    }
    private HashSet<ulong> ChatPeers()
    {
        var peers = RunManager.Instance.DebugOnlyGetState()?.Players.Select(player => player.NetId).ToHashSet() ?? new();
        if (net is NetHostGameService host) peers.IntersectWith(host.ConnectedPeers.Select(peer => peer.peerId).Append(host.NetId));
        return peers;
    }
    private string PraiseText(TacticalPraise praise) => $"→ {SenderName(praise.Recipient)}  {PraiseLines.All[praise.Line]}";

    private void Receive(TacticalChatMessage message, ulong sender)
    {
        if (net == null || message.Run != run || message.Text == null || message.Tag == null
            || message.Text.Length > 160 || message.Tag.Length > 120 || string.IsNullOrWhiteSpace(message.Text)) return;
        message.Text = string.Concat(message.Text.Where(character => !char.IsControl(character))).Trim();
        message.Tag = string.Concat(message.Tag.Where(character => !char.IsControl(character))).Trim();
        if (message.Text.Length == 0) return;
        var players = ChatPeers();
        bool client = net.Type == NetGameType.Client;
        ulong author = client ? message.Sender : sender;
        if (client)
        {
            if (net is not NetClientGameService service || sender != service.HostNetId || !players.Contains(author) || message.Sequence <= seen) return;
        }
        else if (!players.Contains(sender) || message.Sequence != 0 || received.TryGetValue(sender, out var last) && Now - last < 0.4) return;

        if (message.Praise is { } praise)
        {
            if (net.Type is not (NetGameType.Host or NetGameType.Client) || author == 0 || praise.Recipient == 0
                || praise.Recipient == author || !players.Contains(praise.Recipient) || praise.Line < 0 || praise.Line >= PraiseLines.All.Count
                || !Enum.IsDefined(praise.Voice) || praise.Id == Guid.Empty || !receivedPraise.Add((author, praise.Id))) return;
            message.Tag = "夸赞";
            message.Text = PraiseText(praise);
        }
        if (!client)
        {
            received[sender] = Now;
            message.Sender = sender; message.Sequence = ++sequence;
            if (net.Type != NetGameType.Singleplayer) net.SendMessage(message);
        }
        seen = message.Sequence;
        AddMessage(message);
        if (message.Praise is { } spoken)
        {
            string fallback(ulong peer) => peer == net.NetId ? "你" :
                RunManager.Instance.DebugOnlyGetState()?.Players.FirstOrDefault(p => p.NetId == peer)?.Creature.Name ?? "队友";
            string words(string from, string to) => $"{from}夸{to}，{PraiseLines.All[spoken.Line]}";
            string from = fallback(author), to = fallback(spoken.Recipient);
            voice.Enqueue("praise." + spoken.Line, words(SpokenName(author) ?? from, SpokenName(spoken.Recipient) ?? to),
                spoken.Voice.ResolveSlot(PlayerSlot(author)), words(from, to));
        }
        if (message.Sender != net.NetId)
        {
            peek.Text = Display(message); peek.Modulate = SenderColor(message.Sender); peekUntil = Now + 6;
            PlayIncoming("chat");
        }
    }
    private static int PlayerSlot(ulong sender) =>
        RunManager.Instance.DebugOnlyGetState()?.Players.ToList().FindIndex(player => player.NetId == sender) ?? -1;
    private Color SenderColor(ulong sender) => CombatPanel.PlayerSlotColor(PlayerSlot(sender));
    private string PlatformName(ulong sender)
    {
        if (net == null) return "";
        try
        {
            string raw = MegaCrit.Sts2.Core.Platform.PlatformUtil.GetPlayerNameRaw(net.Platform, sender);
            return string.Concat(raw.Where(character => !char.IsControl(character))).Trim();
        }
        catch { return ""; }
    }
    private string? SpokenName(ulong sender)
    {
        string name = PlatformName(sender);
        // The game's name lookup returns the transport ID itself when no nickname is available.
        return name.Length == 0 || name == sender.ToString(System.Globalization.CultureInfo.InvariantCulture) ? null : name;
    }
    private string SenderName(ulong sender)
    {
        var players = RunManager.Instance.DebugOnlyGetState()?.Players.ToList();
        string id = "P" + ((players?.FindIndex(player => player.NetId == sender) ?? -1) + 1);
        string name = PlatformName(sender);
        if (name.Length > 24) name = name[..24] + "…";
        return name.Length == 0 ? id : name + " · " + id;
    }
    private string Display(TacticalChatMessage message) => $"{SenderName(message.Sender)} [{message.Tag}]  {message.Text}";
    private void AddMessage(TacticalChatMessage message)
    {
        history.Add(message);
        if (history.Count > 80) history.RemoveAt(0);
        if (!expanded && net != null && message.Sender != net.NetId) unread++;
        if (!panel.Visible) return;
        // Keep the visible rows intact during scrollback, even when the oldest entry expires.
        if (!followNewest) { newerMessagesPending = true; return; }
        if (newerMessagesPending) { Render(); return; }
        if (messages.GetChildCount() >= (expanded ? 80 : 3))
        {
            var oldest = messages.GetChild(0);
            messages.RemoveChild(oldest); oldest.QueueFree();
        }
        AddLine(message);
        FollowTail();
    }

    private void ShowPendingHistory()
    {
        if (GodotObject.IsInstanceValid(root) && root.IsInsideTree() && panel.Visible && followNewest && newerMessagesPending) Render();
    }
    private void Render()
    {
        newerMessagesPending = false;
        foreach (Node child in messages.GetChildren()) { messages.RemoveChild(child); child.QueueFree(); }
        foreach (var message in expanded ? history : history.TakeLast(3)) AddLine(message);
        followNewest = true;
        FollowTail();
    }
    private void AddLine(TacticalChatMessage message)
    {
        var line = new RichTextLabel { FitContent = true, ScrollActive = false, BbcodeEnabled = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(400, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        messages.AddChild(line);
        line.PushColor(SenderColor(message.Sender)); line.AddText(SenderName(message.Sender)); line.Pop();
        if (message.Praise is { } praise)
        {
            line.AddText(" [夸赞] → ");
            line.PushColor(SenderColor(praise.Recipient)); line.AddText(SenderName(praise.Recipient)); line.Pop();
            line.AddText("  " + PraiseLines.All[praise.Line]);
        }
        else line.AddText($" [{message.Tag}]  {message.Text}");
    }
    private void FollowTail()
    {
        // Wrapping can change the scroll range again after the first layout pass.
        if (followNewest)
        {
            var bar = scroll.GetVScrollBar();
            bar.Value = bar.MaxValue;
        }
    }
}

internal sealed partial class CombatPanel
{
    internal bool WheelOpen => view.IsOpen;
    internal void SuspendForChat()
    {
        view.Close(); ClosePartyInspector(); keyDialog.Close();
    }

    internal string? ChatTag(bool includeRequest = false)
    {
        if (state == null || !MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress) return null;
        var request = includeRequest ? displayed.FirstOrDefault(request => request.Active && request.Id == replySelection) : null;
        return request == null ? "战斗" : Needs.ShortText(request.Need) + " · " + state.Creatures.FirstOrDefault(creature => creature.CombatId == request.Target)?.Name;
    }
}

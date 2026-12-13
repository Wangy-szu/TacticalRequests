using Godot;
using System.Text;
using System.Text.Json;
using System.Reflection;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Logging;
using TacticalRequests.Core;

namespace TacticalRequests;

public sealed class NativeSlMessage : INetMessage
{
    public byte Kind { get; set; }
    public string Scope { get; set; } = "";
    public string Key { get; set; } = "";
    public string Token { get; set; } = "";
    public string Hash { get; set; } = "";
    public ulong[] Members { get; set; } = [];
    public int Count { get; set; }
    public int Index { get; set; }
    public byte[] Data { get; set; } = [];
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;
    public bool Valid() => Kind <= 7 && Scope is { Length: <= 256 } && Key is { Length: <= 1024 }
        && Token is { Length: <= 32 } && Hash is { Length: <= 64 } && Data is { Length: <= SlTransfer.ChunkSize }
        && Members is { Length: >= 1 and <= 4 } && Members.Distinct().Count() == Members.Length;
    public void Serialize(PacketWriter writer)
    {
        if (!Valid()) throw new InvalidDataException("Invalid native SL message");
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(this);
        if (data.Length > 14000) throw new InvalidDataException("Native SL packet too large");
        writer.WriteUShort((ushort)data.Length); writer.WriteBytes(data, data.Length);
    }
    public void Deserialize(PacketReader reader)
    {
        int size = reader.ReadUShort(); if (size > 14000) throw new InvalidDataException("Native SL packet too large");
        byte[] data = new byte[size]; for (int i = 0; i < size; i++) data[i] = reader.ReadByte();
        var message = JsonSerializer.Deserialize<NativeSlMessage>(data) ?? throw new InvalidDataException("Missing native SL packet");
        Kind = message.Kind; Scope = message.Scope; Key = message.Key; Token = message.Token; Hash = message.Hash;
        Members = message.Members; Count = message.Count; Index = message.Index; Data = message.Data;
        if (!Valid()) throw new InvalidDataException("Invalid native SL packet");
    }
}

internal sealed class NativeSlCoordinator
{
    internal static NativeSlCoordinator? Active;
    internal static bool IsLoading => Active?.loading == true;
    internal void SetFont(Font font) { caption.AddThemeFontOverride("font", font); dismiss.AddThemeFontOverride("font", font); }
    private const string Protocol = "native-sl-1";
    private readonly NGame game;
    private readonly ColorRect overlay = new() { Color = new Color(0, 0, 0, 0.65f), MouseFilter = Control.MouseFilterEnum.Stop, Visible = false };
    private readonly Label caption = new() { Text = "正在准备 SL…", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button dismiss = new() { Text = "知道了", Visible = false };
    private INetGameService? net;
    private object? runInstance;
    private string scope = "";
    private readonly Dictionary<ulong, double> capabilities = new();
    private readonly HashSet<string> attempted = new();
    private SlCommitGate? gate;
    private NativeSlMessage? pending;
    private SlTransfer? transfer;
    private SerializableRun? prepared;
    private bool acknowledged, loading, failed, wasPaused, locallyLoaded, recovering;
    private string failureReason = "";
    private Task? loadTask;
    private double heartbeat, deadline;
    private double Now => Time.GetTicksMsec() / 1000.0;
    private bool Host => net?.Type != NetGameType.Client;
    private HashSet<ulong> Members
    {
        get
        {
            var members = RunManager.Instance.DebugOnlyGetState()?.Players.Select(player => player.NetId).ToHashSet() ?? [];
            if (net is NetHostGameService host) members.IntersectWith(host.ConnectedPeers.Select(peer => peer.peerId).Append(host.NetId));
            return members;
        }
    }
    private IEnumerable<SlApproval> Approvals => (CombatPanel.Active?.SlApprovals() ?? []).Concat(RewardSlPanel.Active?.SlApprovals() ?? []);
    private bool Consents(NativeSlMessage message, bool all) => net != null && Members.SetEquals(message.Members)
        && Approvals.Any(approval => approval.Key == message.Key && approval.Members.SetEquals(message.Members)
            && (all ? approval.Accepted.SetEquals(message.Members) : approval.Accepted.Contains(net.NetId)));
    internal static void Ensure(NGame game) { if (!game.HasNode("TacticalNativeSl")) _ = new NativeSlCoordinator(game); }
    private NativeSlCoordinator(NGame game)
    {
        this.game = game; Active = this;
        var layer = new CanvasLayer { Name = "TacticalNativeSl", Layer = 100 }; game.AddChild(layer);
        layer.AddChild(overlay); overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        overlay.AddChild(caption); caption.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); caption.AddThemeFontSizeOverride("font_size", 32);
        overlay.AddChild(dismiss); dismiss.Pressed += () => { overlay.Hide(); dismiss.Hide(); };
        SetFont(game.GetThemeDefaultFont());
        var timer = new Godot.Timer { WaitTime = 0.1, Autostart = true }; layer.AddChild(timer); timer.Timeout += Tick;
        layer.TreeExiting += () => { net?.UnregisterMessageHandler<NativeSlMessage>(Receive); NativeSlLoad.BlockInput = false; Active = null; };
    }
    private NativeSlMessage Message(byte kind) => new() { Kind = kind, Scope = scope, Key = pending?.Key ?? "", Token = pending?.Token ?? "",
        Hash = pending?.Hash ?? Protocol, Members = pending?.Members ?? Members.ToArray(), Count = pending?.Count ?? 0 };
    private void Tick()
    {
        try { Update(); }
        catch (Exception error) { GD.PushWarning("[TacticalRequests] Native SL: " + error); Abort("SL 准备失败：" + error.Message); }
    }
    private void Update()
    {
        if (loading)
        {
            if (failed && loadTask?.IsCompleted == true) { _ = FailToMenu(); return; }
            if (!failed && net?.IsConnected != true) { Abort("SL 期间连接中断，存档已保留"); return; }
            if (!failed && net is NetHostGameService host && pending != null
                && !pending.Members.All(id => id == host.NetId || host.ConnectedPeers.Any(peer => peer.peerId == id)))
            { Abort("SL 期间有玩家离线，存档已保留"); return; }
            if (!failed && Now > deadline) Abort("SL 加载超时，存档已保留");
            return;
        }
        var manager = RunManager.Instance; var run = manager.DebugOnlyGetState();
        string next = run == null ? "" : $"{run.Rng.Seed}|{run.RunLocation}";
        if (!ReferenceEquals(net, manager.NetService) || !ReferenceEquals(run, runInstance) || next != scope)
        {
            if (pending != null) Abort("SL 场景已变化，请重新申请");
            net?.UnregisterMessageHandler<NativeSlMessage>(Receive); net = manager.NetService; scope = next; runInstance = run;
            net?.RegisterMessageHandler<NativeSlMessage>(Receive); capabilities.Clear(); attempted.Clear(); heartbeat = 0;
        }
        if (net?.IsConnected != true || run == null) return;
        var members = Members;
        if (Now >= heartbeat)
        {
            heartbeat = Now + 1; capabilities[net.NetId] = Now;
            net.SendMessage(new NativeSlMessage { Kind = 0, Scope = scope, Hash = Protocol, Members = members.ToArray() });
        }
        if (pending == null && Host && members.Count > 0 && members.All(id => capabilities.TryGetValue(id, out var seen) && Now - seen < 4))
        {
            var approval = Approvals.FirstOrDefault(approval => approval.Accepted.SetEquals(members) && approval.Members.SetEquals(members) && !attempted.Contains(approval.Key));
            if (approval != null && manager.ActionExecutor.CurrentlyRunningAction == null && !manager.IsChangingRooms
                && SaveManager.Instance.CurrentRunSaveTask?.IsCompleted != false) Prepare(approval);
        }
        if (pending == null) return;
        if (!Consents(pending, Host) || Now > deadline) { Abort("SL 确认已变化或超时，请重新申请"); return; }
        if (!acknowledged && prepared != null && manager.ActionExecutor.CurrentlyRunningAction == null && !manager.IsChangingRooms)
        {
            Freeze(); acknowledged = true;
            if (Host) gate!.Ready(net.NetId, pending.Token, pending.Hash); else net.SendMessage(Message(3));
        }
        if (Host && gate?.Commit() == true)
        {
            net.SendMessage(Message(4)); StartLoad();
        }
    }
    private void Prepare(SlApproval approval)
    {
        failed = false;
        attempted.Add(approval.Key);
        var saves = SaveManager.Instance;
        var result = net!.Type == NetGameType.Singleplayer ? saves.LoadRunSave() : saves.LoadAndCanonicalizeMultiplayerRunSave(net.NetId);
        if (!result.Success || result.SaveData == null) { Notice("当前没有可加载的有效存档"); return; }
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializationUtility.ToJson(result.SaveData));
        prepared = Validate(bytes, Members);
        var encoded = SlTransfer.Encode(bytes);
        pending = new NativeSlMessage { Kind = 1, Scope = scope, Key = approval.Key, Token = Guid.NewGuid().ToString("N"),
            Hash = encoded.Hash, Count = encoded.Chunks.Length, Members = Members.ToArray() };
        deadline = Now + 20; gate = new SlCommitGate(pending.Members, pending.Token, pending.Hash); acknowledged = false;
        Backup(bytes); net.SendMessage(pending);
        for (int i = 0; i < encoded.Chunks.Length; i++) { var chunk = Message(2); chunk.Index = i; chunk.Data = encoded.Chunks[i]; net.SendMessage(chunk); }
    }
    private SerializableRun Validate(byte[] bytes, IReadOnlySet<ulong> members)
    {
        var save = JsonSerializer.Deserialize(bytes, JsonSerializationUtility.GetTypeInfo<SerializableRun>()) ?? throw new InvalidDataException("SL 存档为空");
        if (save.SchemaVersion != SaveManager.Instance.GetLatestSchemaVersion<SerializableRun>() || !members.SetEquals(save.Players.Select(player => player.NetId)))
            throw new InvalidDataException("SL 存档版本或玩家不匹配");
        var state = RunState.FromSerializable(save);
        if (state.Rng.Seed.ToString() != RunManager.Instance.DebugOnlyGetState()?.Rng.Seed.ToString()) throw new InvalidDataException("SL 存档不属于当前对局");
        return save;
    }
    private void Backup(byte[] bytes)
    {
        var store = (ISaveStore)typeof(SaveManager).GetField("_saveStore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(SaveManager.Instance)!;
        var local = store is CloudSaveStore cloud ? cloud.LocalStore : store;
        local.CreateDirectory("tactical_requests/sl-backups");
        local.WriteFile("tactical_requests/sl-backups/" + Guid.NewGuid().ToString("N") + ".json", Encoding.UTF8.GetString(bytes));
    }
    private void Freeze()
    {
        wasPaused = RunManager.Instance.ActionExecutor.IsPaused; RunManager.Instance.ActionExecutor.Pause();
        overlay.Show(); dismiss.Hide(); NativeSlLoad.BlockInput = true; caption.Text = "SL：正在等待队友就绪…";
    }
    private void Receive(NativeSlMessage message, ulong sender)
    {
        try
        {
            if (net == null || !message.Valid() || message.Scope != scope) return;
            if (message.Kind == 0)
            { if (Members.Contains(sender) && message.Hash == Protocol && Members.SetEquals(message.Members)) capabilities[sender] = Now; return; }
            if (Host)
            {
                if (pending == null || !pending.Members.Contains(sender) || message.Token != pending.Token || message.Key != pending.Key || message.Hash != pending.Hash
                    || !pending.Members.ToHashSet().SetEquals(message.Members)) return;
                if (message.Kind == 3 && !loading && Consents(pending, true)) gate!.Ready(sender, message.Token, message.Hash);
                else if (message.Kind == 6 && loading) { gate!.Loaded(sender, message.Token, message.Hash); TryResume(); }
                else if (message.Kind == 5) Abort("队友取消或无法完成 SL");
                return;
            }
            if (net is not NetClientGameService client || sender != client.HostNetId) return;
            if (message.Kind == 1 && pending == null && !loading && message.Token.Length == 32 && Members.SetEquals(message.Members) && Consents(message, false))
            { pending = message; transfer = new SlTransfer(message.Hash, message.Count); prepared = null; acknowledged = false; failed = false; deadline = Now + 20; }
            else if (pending != null && message.Token == pending.Token && message.Key == pending.Key && message.Hash == pending.Hash)
            {
                if (message.Kind == 2 && !loading && transfer != null)
                {
                    if (!transfer.Add(message.Index, message.Data)) throw new InvalidDataException("SL 数据块不合法");
                    if (transfer.Complete && prepared == null) { byte[] bytes = transfer.Decode(); prepared = Validate(bytes, pending.Members.ToHashSet()); Backup(bytes); }
                }
                else if (message.Kind == 4 && acknowledged && !loading && Consents(pending, false)) StartLoad();
                else if (message.Kind == 7 && loading && locallyLoaded && !failed) Resume();
                else if (message.Kind == 5) Abort("主机取消了 SL");
            }
        }
        catch (Exception error) { GD.PushWarning("[TacticalRequests] Native SL receive: " + error.Message); Abort("SL 校验失败，保留当前存档"); }
    }
    private void StartLoad()
    {
        if (prepared == null || net == null || pending == null) return;
        loading = true; locallyLoaded = false; failed = false; deadline = Now + 90; caption.Text = "SL：正在加载存档…";
        loadTask = LoadAsync(prepared, net);
    }
    private async Task LoadAsync(SerializableRun save, INetGameService connection)
    {
        try
        {
            await NativeSlLoad.Execute(save, connection);
            locallyLoaded = true;
            if (failed) { await FailToMenu(); return; }
            caption.Text = "SL：等待全员加载完成…";
            if (Host) { gate!.Loaded(connection.NetId, pending!.Token, pending.Hash); TryResume(); } else connection.SendMessage(Message(6));
        }
        catch (Exception error) { GD.PushWarning("[TacticalRequests] Native SL load: " + error); Abort("SL 加载失败，存档保留，可从主菜单继续"); await FailToMenu(); }
    }
    private void TryResume()
    { if (Host && pending != null && gate?.Finish() == true) { net!.SendMessage(Message(7)); Resume(); } }
    private void Resume()
    {
        RunManager.Instance.ActionExecutor.Unpause(); overlay.Hide(); NativeSlLoad.BlockInput = false;
        loading = false; pending = null; prepared = null; transfer = null; Notice("内置 SL 已完成");
    }
    private void Abort(string reason)
    {
        failureReason = reason;
        if (pending != null && !failed) { try { net?.SendMessage(Message(5)); } catch { } }
        failed = true;
        gate?.Cancel();
        if (!loading)
        {
            if (acknowledged && !wasPaused) RunManager.Instance.ActionExecutor.Unpause();
            overlay.Hide(); NativeSlLoad.BlockInput = false; pending = null; prepared = null; transfer = null; acknowledged = false;
        }
        else if (loadTask?.IsCompleted == true) _ = FailToMenu();
        Notice(reason);
    }
    private async Task FailToMenu()
    {
        if (recovering) return;
        recovering = true;
        NativeSlLoad.PreservedConnection = null; NativeSlLoad.BlockInput = false; overlay.Hide();
        pending = null; prepared = null; transfer = null;
        try
        {
            await game.ReturnToMainMenu();
            caption.Text = failureReason + "\n存档已保留，可从主菜单继续。";
            dismiss.Position = game.GetViewportRect().Size / 2 + new Vector2(-70, 100);
            overlay.Show(); dismiss.Show(); dismiss.GrabFocus();
        }
        finally { loading = false; recovering = false; }
    }
    private void Notice(string text) => TacticalChat.Active?.Publish("native-sl:" + text + ":" + (int)Now, net?.NetId ?? 0, text);
}

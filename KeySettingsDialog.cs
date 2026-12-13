using Godot;
using TacticalRequests.Core;

namespace TacticalRequests;

internal sealed class KeySettingsDialog
{
    private static Button AddButton(HBoxContainer parent, string text, Action action) { var button = new Button { Text = text }; parent.AddChild(button); button.Pressed += action; return button; }
    private KeyChord? pendingConflict;
    private Button allowConflict = null!;
    public Control Root = null!;
    public static KeySettingsDialog? Active;
    private readonly KeyBindings keys;
    private readonly Action changed;
    private readonly Action opening;
    public string? capturingKey;
    private Label keyNotice = null!;
    private readonly OptionButton voicePicker = new() { Name = "VoiceChoicePicker" };
    public readonly Dictionary<string,Button> keyButtons = new();
    public bool IsOpen => Root.Visible;
    public KeySettingsDialog(Control parent, KeyBindings keys, Action changed, Action opening, bool besideDrawPile = false)
    {
        this.keys = keys; this.changed = changed; this.opening = opening;
        var entry = new Button { Name = "KeySettingsButton", Text = "按键设置" }; parent.AddChild(entry);
        Root = new ColorRect { Name = "KeySettings", Color = new Color(0,0,0,0.6f), Visible = false };
        parent.AddChild(Root); Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer { Position = new Vector2(650,120), CustomMinimumSize = new Vector2(620,0) };
        panel.AddThemeStyleboxOverride("panel", WheelView.BoxStyle()); Root.AddChild(panel);
        var body = new VBoxContainer(); panel.AddChild(body);
        body.AddChild(new Label { Text = "快捷键设置 · 点击右侧按钮后按新组合键" });
        keyNotice = new Label { Text = "全局快捷键使用 Alt/Ctrl。Esc 取消录入或关闭。", AutowrapMode = TextServer.AutowrapMode.WordSmart }; body.AddChild(keyNotice);
        var preferenceRow = new HBoxContainer(); body.AddChild(preferenceRow);
        preferenceRow.AddChild(new Label { Text = "我的播报音色" });
        preferenceRow.AddChild(voicePicker);
        voicePicker.TooltipText = "队友听到你的请求和回应时会使用这个音色";
        voicePicker.AddItem("自动（按队伍位置）", (int)VoiceChoice.Automatic);
        for (int slot = 0; slot < SpeechMix.VoiceNames.Length; slot++)
            voicePicker.AddItem(SpeechMix.VoiceNames[slot], slot + 1);
        RefreshVoiceChoice();
        voicePicker.ItemSelected += index =>
        {
            var choice = (VoiceChoice)voicePicker.GetItemId((int)index);
            capturingKey = null; pendingConflict = null; allowConflict.Hide();
            if (RequestVoice.Preference.TrySet(choice))
                keyNotice.Text = $"已保存「{voicePicker.GetItemText((int)index)}」，从下一条请求或回应起生效。";
            else { RefreshVoiceChoice(); keyNotice.Text = "未能保存音色，请检查游戏用户目录的写入权限。"; }
        };
        var voices = new HBoxContainer(); body.AddChild(voices);
        voices.AddChild(new Label { Text = "语音试听" });
        for (int slot = 0; slot < SpeechMix.VoiceNames.Length; slot++)
        {
            int preset = slot;
            AddButton(voices, SpeechMix.VoiceNames[preset], () => PreviewVoice(preset));
        }
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(590,500) }; body.AddChild(scroll);
        void Layout() { var size = parent.GetViewportRect().Size; entry.Position = new Vector2(besideDrawPile ? 130 : 12, size.Y - 52); panel.Position = new Vector2(Math.Max(12,(size.X - 620)/2),Math.Max(12,(size.Y - 700)/2)); scroll.CustomMinimumSize = new Vector2(590,Math.Clamp(size.Y - 340,100,500)); }
        Root.Resized += Layout; Layout();
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; scroll.AddChild(list);
        list.AddChild(new Label {
            Name = "WheelInstructions",
            Text = "点击扇区或按格子快捷键发送。自己的轮盘按 Tab 切换交互牌和药水。怪物轮盘前四格固定，后两格显示队友可对目标使用的手牌和药水，按 Tab 或点击箭头翻页。按 Esc 关闭。",
            CustomMinimumSize = new Vector2(560, 0),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        });
        foreach (var action in KeyBindings.Actions)
        {
            if (action == "单机测试" && !BuildFeatures.SoloTestingEnabled) continue;
            var row = new HBoxContainer(); list.AddChild(row);
            row.AddChild(new Label { Text = action, CustomMinimumSize = new Vector2(300,0) });
            var button = AddButton(row, keys.Values[action].ToString(), () => { pendingConflict = null; allowConflict?.Hide(); capturingKey = action; keyNotice.Text = "请按「" + action + "」的新按键；Esc 取消"; });
            button.CustomMinimumSize = new Vector2(230,0); keyButtons[action] = button;
        }
        var footer = new HBoxContainer(); body.AddChild(footer);
        allowConflict = AddButton(footer, "仍然使用此按键", () => {
            if (capturingKey != null && pendingConflict != null) {
                if (keys.Replace(capturingKey,pendingConflict,out var message)) { capturingKey = null; RefreshLabels(); }
                keyNotice.Text = message;
            }
            pendingConflict = null; allowConflict.Hide();
        });
        allowConflict.Hide();
        AddButton(footer, "恢复默认", () => { pendingConflict = null; allowConflict.Hide(); capturingKey = null; keys.Reset(out var message); keyNotice.Text = message; RefreshLabels(); });
        AddButton(footer, "关闭", () => { Close(); });
        entry.Pressed += Open;
        Root.TreeExiting += () => { if (ReferenceEquals(Active,this)) Active = null; };
    }
    private void RefreshVoiceChoice() => voicePicker.Select(voicePicker.GetItemIndex((int)RequestVoice.Preference.Current));
    public void Open() { opening(); capturingKey = null; pendingConflict = null; allowConflict.Hide(); RefreshVoiceChoice(); Active = this; Root.Show(); }
    public void Close() { TacticalChat.Active?.StopVoicePreview(); capturingKey = null; pendingConflict = null; allowConflict.Hide(); Root.Hide(); if (ReferenceEquals(Active,this)) Active = null; }
    private void PreviewVoice(int slot)
    {
        if (TacticalChat.Active is not { } chat) { keyNotice.Text = "语音尚未就绪，请稍后再试。"; return; }
        string name = SpeechMix.VoiceNames[slot];
        keyNotice.Text = $"正在准备{name}…";
        if (!chat.TryPreviewVoice(slot, source =>
        {
            if (!GodotObject.IsInstanceValid(keyNotice) || !IsOpen) return;
            keyNotice.Text = source == null ? "未能生成语音，请确认已安装完整 VoicePack。" :
                $"正在试听{name}（{(source == "Kokoro" ? "离线语音" : "系统语音")}）";
        })) keyNotice.Text = "正在播报队伍指令，结束后可以试听。";
    }
    private void RefreshLabels() { foreach (var pair in keyButtons) pair.Value.Text = keys.Values[pair.Key].ToString(); changed(); }
    public bool Handle(InputEventKey key)
    {
        if (!IsOpen) return false;
        if (key.Echo) return true;
        if (key.Keycode == Key.Escape) { if (capturingKey != null) { capturingKey = null; pendingConflict = null; allowConflict.Hide(); keyNotice.Text = "已取消录入"; } else Close(); return true; }
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        if (capturingKey == null || code is Key.Alt or Key.Ctrl or Key.Shift or Key.Meta) return true;
        if (key.MetaPressed) { keyNotice.Text = "暂不支持 Meta 组合"; return true; }
        var chord = new KeyChord(code,key.AltPressed,key.CtrlPressed,key.ShiftPressed);
        var collisions = InputMap.GetActions().Where(a => InputMap.ActionGetEvents(a).OfType<InputEventKey>().Any(e =>
            (e.PhysicalKeycode == Key.None ? e.Keycode : e.PhysicalKeycode) == code && e.AltPressed == key.AltPressed && e.CtrlPressed == key.CtrlPressed && e.ShiftPressed == key.ShiftPressed)).Select(a => a.ToString()).Take(3).ToArray();
        if (collisions.Length > 0) { pendingConflict = chord; allowConflict.Show(); keyNotice.Text = "与已注册操作冲突：" + string.Join("、",collisions) + "。可换键，或点击仍然使用。"; return true; }
        pendingConflict = null; allowConflict.Hide();
        if (keys.Replace(capturingKey, chord, out var message)) { capturingKey = null; RefreshLabels(); }
        keyNotice.Text = message; return true;
    }
}

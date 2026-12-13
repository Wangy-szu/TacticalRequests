using Godot;
using TacticalRequests.Core;

namespace TacticalRequests;

internal sealed record PotionWheelOption(PotionOffer Offer, string Text, string Description);
internal sealed record CardWheelOption(CardOffer Offer, string Text, string Description);

// Native Godot controls + draw callback: no custom C# scene registration required.
internal sealed class WheelView
{
    public readonly KeyBindings Keys = new();
    public int FontSize { get; private set; } = 28;
    private Font? officialFont;
    internal void SetFont(Font font)
    {
        if (ReferenceEquals(officialFont, font)) return;
        officialFont = font;
        Root.Theme ??= new Theme(); Root.Theme.DefaultFont = font;
        if (Rows.Theme != null) Rows.Theme.DefaultFont = font;
        foreach (var label in labels.GetChildren().OfType<Label>()) label.AddThemeFontOverride("font", font);
        center.AddThemeFontOverride("font", font);
    }
    public void SetFontSize(int size)
    {
        if (Rows.Theme != null && FontSize == size) return;
        FontSize = size;
        var theme = new Theme { DefaultFontSize = size, DefaultFont = officialFont };
        theme.SetFontSize("font_size", "Label", size);
        theme.SetFontSize("font_size", "Button", size);
        Rows.Theme = theme;
        foreach (var label in labels.GetChildren().OfType<Label>()) label.AddThemeFontSizeOverride("font_size", size);
        center.AddThemeFontSizeOverride("font_size", size);
    }
    public readonly Control Root = new() { Name = "WheelRoot", MouseFilter = Control.MouseFilterEnum.Ignore };
    public readonly Control Inbox = new() { Name = "Requests", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    public readonly Control Rows = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect backdrop = new() { Name = "WheelOverlay", Color = new Color(0, 0, 0, 0.12f), Visible = false };
    private readonly Control wheel = new() { Name = "Wheel", Size = new Vector2(440, 440), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Control labels = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label center = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Action<Need> selected;
    private bool self;
    private bool slOnly;
    private bool potionMode;
    private int potionPage;
    private PotionWheelOption[] potionOptions = [];
    private CardWheelOption[] cardOptions = [];
    private EnemyWheelOption[] enemyOptions = [];
    private int artifactStacks;
    private const int EnemyPageSize = 2;
    internal Action<EnemyWheelOption>? EnemySelected;
    private int PageSize => !self ? EnemyPageSize : potionMode ? 8 : 7;
    private int OptionCount => !self ? enemyOptions.Length : potionMode ? potionOptions.Length : cardOptions.Length;
    private int LastPage => Math.Max(0, (OptionCount - 1) / PageSize);
    internal Action<PotionOffer>? PotionSelected;
    internal Action<CardOffer>? CardSelected;
    internal ulong? PraiseRecipient { get; private set; }
    internal Func<ulong, int, bool>? PraiseSelected;
    internal Action? PraiseClosed;
    private readonly Label praiseStatus = new() { Name = "PraiseStatus", Visible = false,
        Text = "未发出，稍后再试", HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly HBoxContainer tabs = new();
    private readonly Label empty = new() { Text = "队友暂无可对你使用的药水", MouseFilter = Control.MouseFilterEnum.Ignore };
    internal bool PotionMode => potionMode;
    internal void SetPotions(IEnumerable<PotionWheelOption> options) => potionOptions = options.ToArray();
    internal void SetCards(IEnumerable<CardWheelOption> options) => cardOptions = options.ToArray();
    internal void SetEnemyOptions(IEnumerable<EnemyWheelOption> options, int stacks)
    {
        var current = options.ToArray();
        if (stacks == artifactStacks && current.SequenceEqual(enemyOptions)) return;
        artifactStacks = stacks; enemyOptions = current;
        if (IsOpen && !self && PraiseRecipient == null) { potionPage = Math.Min(potionPage, LastPage); hovered = -1; RebuildLabels(); wheel.QueueRedraw(); }
    }
    private int hovered = -1;
    private Need[] Slots => potionMode ? Enumerable.Repeat(Need.PotionSupport, Math.Min(8, Math.Max(0, potionOptions.Length - potionPage * 8))).ToArray()
        : slOnly ? [Need.RequestSl] : self ? [Need.RequestSl, ..Enumerable.Repeat(Need.CardSupport, Math.Min(7, Math.Max(0, cardOptions.Length - potionPage * 7)))]
        : [..Needs.Enemy, ..enemyOptions.Skip(potionPage * EnemyPageSize).Take(EnemyPageSize).Select(o => o.Kind)];
    private int SlotCount => PraiseRecipient.HasValue ? PraiseLines.All.Count : Slots.Length;
    private int SectorCount => self || PraiseRecipient.HasValue ? SlotCount : Needs.Enemy.Length + EnemyPageSize;
    private EnemyWheelOption? EnemyOption(int slot) => !self && slot >= Needs.Enemy.Length
        ? enemyOptions.ElementAtOrDefault(potionPage * EnemyPageSize + slot - Needs.Enemy.Length) : null;
    private bool Enabled(int slot) => slot >= 0 && slot < SlotCount && (PraiseRecipient.HasValue || Slots[slot] != Need.BreakArtifact || artifactStacks > 0);
    private void Choose(int slot)
    {
        if (PraiseRecipient is { } recipient)
        {
            if (PraiseSelected?.Invoke(recipient, slot) != true) { praiseStatus.Show(); return; }
        }
        else if (EnemyOption(slot) is { } enemy) EnemySelected?.Invoke(enemy);
        else if (potionMode) PotionSelected?.Invoke(potionOptions[potionPage * 8 + slot].Offer);
        else if (self && slot > 0) CardSelected?.Invoke(cardOptions[potionPage * 7 + slot - 1].Offer);
        else selected(Slots[slot]);
        Close();
    }
    private void ChangeTab(bool potions)
    { potionMode = potions && !slOnly; potionPage = 0; hovered = -1; RebuildLabels(); wheel.QueueRedraw(); }
    private void ChangePage(int next)
    { potionPage = Math.Clamp(next, 0, LastPage); hovered = -1; RebuildLabels(); wheel.QueueRedraw(); }
    private static string SlotText(Need need) => need == Need.RequestSl ? "SL" : Needs.ShortText(need);
    public bool IsOpen => backdrop.Visible;
    internal bool SlOnly => slOnly;
    private static readonly Vector2 Center = new(220, 220);

    public WheelView(CanvasLayer layer, Action<Need> selected)
    {
        this.selected = selected;
        layer.AddChild(Root); Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Root.AddChild(Inbox); Inbox.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Inbox.AddChild(Rows); Rows.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Root.AddChild(backdrop); backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        backdrop.AddChild(wheel); wheel.AddChild(labels); wheel.AddChild(center);
        center.Position = Center - new Vector2(62, 48); center.Size = new Vector2(124, 96); center.AddThemeFontSizeOverride("font_size", 16);
        center.Modulate = new Color("f3ead7"); center.AddThemeColorOverride("font_outline_color", new Color("08090b")); center.AddThemeConstantOverride("outline_size", 4);
        wheel.AddChild(tabs); tabs.Position = new Vector2(30, -48);
        void Tab(string text, Action action)
        {
            var button = new Button { Text = text }; tabs.AddChild(button); button.Pressed += action;
            var normal = BoxStyle(); normal.ContentMarginTop = normal.ContentMarginBottom = 5;
            var hover = (StyleBoxFlat)normal.Duplicate(); hover.BgColor = new Color("3a3830"); hover.BorderColor = new Color("d4b876");
            button.AddThemeStyleboxOverride("normal", normal); button.AddThemeStyleboxOverride("hover", hover); button.AddThemeStyleboxOverride("pressed", hover);
        }
        Tab("交互牌", () => ChangeTab(false)); Tab("药水", () => ChangeTab(true));
        Tab("◀", () => ChangePage(potionPage - 1));
        Tab("▶", () => ChangePage(potionPage + 1));
        tabs.AddChild(new Label { Name = "PageNumber" });
        wheel.AddChild(empty); empty.Position = new Vector2(25, 110);
        wheel.AddChild(praiseStatus); praiseStatus.Position = new Vector2(0, 435); praiseStatus.Size = new Vector2(440, 38);
        praiseStatus.AddThemeColorOverride("font_color", new Color("ffd07d")); praiseStatus.AddThemeConstantOverride("outline_size", 3);
        wheel.Draw += Draw;
        backdrop.GuiInput += Input;
    }
    internal static StyleBoxFlat BoxStyle() => new() { BgColor = new Color("181b20f5"), BorderColor = new Color("9a855d"),
        BorderWidthBottom = 1, BorderWidthTop = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
        CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3,
        ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 10, ContentMarginBottom = 10 };

    public void Open(bool isSelf, string targetName, Vector2 position, bool slOnly = false) =>
        ShowWheel(isSelf, targetName, position, slOnly, null);
    internal void OpenPraise(ulong recipient, string targetName, Vector2 position) =>
        ShowWheel(false, targetName, position, false, recipient);

    private void ShowWheel(bool isSelf, string targetName, Vector2 position, bool slOnly, ulong? praiseRecipient)
    {
        PraiseRecipient = praiseRecipient;
        this.slOnly = isSelf && slOnly;
        potionMode = false; potionPage = 0;
        self = isSelf; hovered = -1;
        var size = Root.GetViewportRect().Size;
        wheel.Position = new Vector2(Mathf.Clamp(position.X - 220, 8, Math.Max(8, size.X - 448)),
            Mathf.Clamp(position.Y - 220, 86, Math.Max(86, size.Y - 690)));
        center.Text = center.TooltipText = targetName;
        praiseStatus.Hide(); backdrop.TooltipText = "";
        backdrop.Visible = true; RebuildLabels(); wheel.QueueRedraw();
    }
    public void Close()
    {
        backdrop.Visible = false; backdrop.TooltipText = "";
        if (!PraiseRecipient.HasValue) return;
        PraiseRecipient = null;
        PraiseClosed?.Invoke();
    }
    public bool HandleKey(InputEventKey key)
    {
        if (!IsOpen || !key.Pressed) return false;
        if (key.Keycode == Key.Tab && PraiseRecipient.HasValue) return true;
        if (key.Keycode == Key.Tab && self && !slOnly) { if (!key.Echo) ChangeTab(!potionMode); return true; }
        if (!self && key.Keycode == Key.Tab) { if (!key.Echo) ChangePage((potionPage + 1) % (LastPage + 1)); return true; }
        if (key.Keycode == Key.Escape) { Close(); return true; }
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        int slot = Array.FindIndex(KeyBindings.Actions.Skip(8).ToArray(), a => Keys.Values[a].Code == code);
        if (slot < 0 || slot > 8) return false;
        if (!key.Echo && Enabled(slot) && !key.ShiftPressed && !key.AltPressed && !key.CtrlPressed && !key.MetaPressed)
        { Choose(slot); }
        return true;
    }
    public void SetRequestCount(int count)
    {
        Inbox.Visible = count > 0;
    }
    private void RebuildLabels()
    {
        empty.Visible = self && !slOnly && (potionMode ? Slots.Length == 0 : cardOptions.Length == 0);
        empty.Text = potionMode ? "队友暂无可对你使用的药水" : "队友当前没有可用的交互牌";
        empty.Position = new Vector2(25, 295);
        tabs.GetChild<Button>(0).Modulate = new Color(potionMode ? "b6b4ae" : "f0cf89");
        tabs.GetChild<Button>(1).Modulate = new Color(potionMode ? "f0cf89" : "b6b4ae");
        bool pages = !PraiseRecipient.HasValue && !slOnly && LastPage > 0;
        tabs.Visible = self && !slOnly || pages;
        tabs.GetChild<Button>(0).Visible = self; tabs.GetChild<Button>(1).Visible = self;
        tabs.GetChild<Button>(2).Visible = pages; tabs.GetChild<Button>(3).Visible = pages;
        tabs.GetChild<Button>(2).Disabled = potionPage == 0; tabs.GetChild<Button>(3).Disabled = potionPage == LastPage;
        var number = tabs.GetNode<Label>("PageNumber"); number.Visible = pages; number.Text = $"{potionPage + 1}/{LastPage + 1}";
        tabs.Position = new Vector2(Center.X - tabs.GetCombinedMinimumSize().X / 2, -48);
        foreach (Node n in labels.GetChildren()) { labels.RemoveChild(n); n.QueueFree(); }
        int count = SlotCount;
        for (int i = 0; i < count; i++)
        {
            float angle = -Mathf.Pi / 2 + i * Mathf.Tau / SectorCount;
            float width = count <= 6 ? 156 : 108;
            if (PraiseRecipient.HasValue && i % 2 == 0) width = 244;
            var position = Center + Vector2.FromAngle(angle) * 143 - new Vector2(width / 2, 48);
            var (text, detail) = DescribeSlot(i);
            var label = new Label { Name = "Slot" + i, Text = text, ClipText = true, TooltipText = detail, Position = position, Size = new Vector2(width, 96),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = Control.MouseFilterEnum.Ignore };
            label.AddThemeFontSizeOverride("font_size", FontSize); labels.AddChild(label);
            if (officialFont != null) label.AddThemeFontOverride("font", officialFont);
            label.AddThemeColorOverride("font_color", new Color(Enabled(i) ? "e8e2d5" : "868580")); label.AddThemeColorOverride("font_outline_color", new Color("080a0d")); label.AddThemeConstantOverride("outline_size", 3);
        }
    }
    private (string Label, string Detail) DescribeSlot(int slot)
    {
        string key = Keys.Values[KeyBindings.Actions[8 + slot]].ToString();
        if (PraiseRecipient.HasValue)
        {
            string phrase = PraiseLines.All[slot];
            return ($"{key}\n{phrase.TrimEnd('！', '!')}", phrase);
        }
        if (EnemyOption(slot) is { } enemy) return ($"{key} · {enemy.Holder}\n{enemy.Title}", enemy.Description);
        if (potionMode)
        {
            var potion = potionOptions[potionPage * 8 + slot];
            return ($"{key}\n{potion.Text}", potion.Description);
        }
        if (self && slot > 0)
        {
            var card = cardOptions[potionPage * 7 + slot - 1];
            return ($"{key} · {card.Text}", card.Description);
        }
        var need = Slots[slot];
        return ($"{key}\n{SlotText(need)}", FixedDescription(need));
    }
    private string FixedDescription(Need need) => need == Need.BreakArtifact
        ? (artifactStacks > 0 ? $"破除目标的人工制品（{artifactStacks} 层）" : "目标没有人工制品") : Needs.Text(need);
    private int Sector(Vector2 position)
    {
        Vector2 delta = position - wheel.Position - Center;
        if (SlotCount == 0) return -1;
        if (delta.Length() < 73 || delta.Length() > 205) return -1;
        float step = Mathf.Tau / SectorCount;
        int slot = (int)(Mathf.PosMod(delta.Angle() + Mathf.Pi / 2 + step / 2, Mathf.Tau) / step);
        return slot < SlotCount ? slot : -1;
    }
    private void Input(InputEvent e)
    {
        if (!IsOpen) return;
        if (e is InputEventMouseMotion motion)
        {
            int next = Sector(motion.Position);
            backdrop.TooltipText = next < 0 ? "" : DescribeSlot(next).Detail;
            if (next != hovered) { hovered = next; wheel.QueueRedraw(); }
        }
        if (e is not InputEventMouseButton { Pressed: true } mouse) return;
        int slot = Sector(mouse.Position);
        if (mouse.ButtonIndex == MouseButton.Left)
        {
            if (slot >= 0 && !Enabled(slot)) { backdrop.AcceptEvent(); return; }
            if (slot >= 0) Choose(slot); else Close();
        }
        else if (mouse.ButtonIndex == MouseButton.Right) Close();
        backdrop.AcceptEvent();
    }
    private void Draw()
    {
        wheel.DrawCircle(Center + new Vector2(0, 4), 214, new Color("050607c0"));
        wheel.DrawCircle(Center, 211, new Color("0b0d10f5"));
        wheel.DrawArc(Center, 211, 0, Mathf.Tau, 128, new Color("716653"), 3, true);
        wheel.DrawArc(Center, 207, 0, Mathf.Tau, 128, new Color("d2b976"), 1, true);
        float step = Mathf.Tau / Math.Max(1, SectorCount);
        for (int i = 0; i < SectorCount; i++)
        {
            float start = -Mathf.Pi / 2 + i * step - step / 2 + 0.026f;
            float end = start + step - 0.052f;
            var vertices = new List<Vector2>();
            for (int j = 0; j <= 24; j++) vertices.Add(Center + Vector2.FromAngle(Mathf.Lerp(start, end, j / 24f)) * 205);
            for (int j = 24; j >= 0; j--) vertices.Add(Center + Vector2.FromAngle(Mathf.Lerp(start, end, j / 24f)) * 73);
            wheel.DrawColoredPolygon(vertices.ToArray(), new Color(!Enabled(i) ? "16191df5" : i == hovered ? "534a36fa" : "242830f5"));
            if (i == hovered) wheel.DrawArc(Center, 200, start, end, 24, new Color("d9ad5260"), 9, true);
            wheel.DrawArc(Center, 205, start, end, 24, new Color(i == hovered ? "ffe0a0" : "766b55"), i == hovered ? 3 : 1.1f, true);
            wheel.DrawLine(Center + Vector2.FromAngle(start) * 77, Center + Vector2.FromAngle(start) * 203, new Color("07090cb0"), 3, true);
        }
        wheel.DrawCircle(Center, 74, new Color("080a0df5"));
        wheel.DrawCircle(Center, 68, new Color("191b20f5"));
        wheel.DrawArc(Center, 73, 0, Mathf.Tau, 96, new Color("ad9565"), 2, true);
        wheel.DrawArc(Center, 68, 0, Mathf.Tau, 96, new Color("484337"), 1, true);
    }
}

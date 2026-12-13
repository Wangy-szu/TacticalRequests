using Godot;
using System.Text.Json;

namespace TacticalRequests;

internal sealed class ChatPlacement
{
    private const float DragThreshold = 6;
    private readonly Control target, handle, parent;
    private readonly string path;
    private readonly Action? click, afterDrag;
    private Vector2? anchor;
    private Vector2? press;
    private Vector2 grabOffset;
    private bool dragging;

    internal ChatPlacement(Control target, Control handle, string path, Action? click = null, Action? afterDrag = null)
    {
        this.target = target;
        this.handle = handle;
        this.path = path;
        this.click = click;
        this.afterDrag = afterDrag;
        parent = target.GetParent<Control>();
        anchor = Load();
        handle.GuiInput += OnPointer;
        handle.VisibilityChanged += () => { if (!handle.IsVisibleInTree()) Cancel(); };
        var window = handle.GetWindow();
        window.FocusExited += Cancel;
        handle.TreeExiting += () => window.FocusExited -= Cancel;
    }

    internal void Layout(Vector2 fallback)
    {
        var position = fallback;
        if (dragging) position = target.Position;
        else if (anchor is { } saved)
        {
            // The title stays put when opening the composer changes the panel height.
            var range = Travel(handle.Size);
            position = range.Position + saved * range.Size;
        }
        SetPosition(position);
    }

    private Rect2 Travel(Vector2 size)
    {
        var space = (parent.Size - size).Max(Vector2.Zero);
        var margin = (space / 2).Min(new Vector2(8, 8));
        return new Rect2(margin, space - margin * 2);
    }

    private void SetPosition(Vector2 position)
    {
        var limits = Travel(target.Size);
        position = position.Clamp(limits.Position, limits.End);
        var belt = PotionPopupLayer.BeltRect(parent);
        if (new Rect2(position, target.Size).Intersects(belt)) position.Y = Math.Min(limits.End.Y, belt.End.Y + 4);
        target.Position = position;
    }

    private void OnPointer(InputEvent input)
    {
        if (input is not InputEventMouse mouse) return;
        if (mouse is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            handle.AcceptEvent();
            if (button.IsCanceled()) { Cancel(); return; }
            var point = ParentPoint(mouse);
            if (button.Pressed)
            {
                press = point;
                grabOffset = point - target.Position;
                dragging = false;
            }
            else if (press is { } start)
            {
                Move(point, start);
                if (dragging) { Save(); afterDrag?.Invoke(); }
                else if (new Rect2(Vector2.Zero, handle.Size).HasPoint(mouse.Position)) click?.Invoke();
                Cancel();
            }
        }
        else if (mouse is InputEventMouseMotion motion && press is { } start)
        {
            handle.AcceptEvent();
            if ((motion.ButtonMask & MouseButtonMask.Left) != 0) Move(ParentPoint(mouse), start);
            else Cancel();
        }
    }

    private Vector2 ParentPoint(InputEventMouse mouse) =>
        parent.GetGlobalTransformWithCanvas().AffineInverse() * (handle.GetGlobalTransformWithCanvas() * mouse.Position);

    private void Move(Vector2 point, Vector2 start)
    {
        if (!dragging && point.DistanceSquaredTo(start) < DragThreshold * DragThreshold) return;
        dragging = true;
        SetPosition(point - grabOffset);
    }

    private void Cancel() { press = null; dragging = false; }

    private void Save()
    {
        var range = Travel(handle.Size);
        var position = ((target.Position - range.Position) / range.Size.Max(Vector2.One)).Clamp(Vector2.Zero, Vector2.One);
        anchor = position;
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Write);
        file?.StoreString(JsonSerializer.Serialize(new[] { position.X, position.Y }));
        if (file?.GetError() != Error.Ok) GD.PushWarning($"[TacticalRequests] Could not save position to {path}.");
    }

    private Vector2? Load()
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file == null) return null;
        try
        {
            var saved = JsonSerializer.Deserialize<float[]>(file.GetAsText());
            if (saved is [var x, var y] && x is >= 0 and <= 1 && y is >= 0 and <= 1) return new Vector2(x, y);
        }
        catch (JsonException) { }
        return null;
    }
}

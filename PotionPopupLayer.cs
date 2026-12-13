using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Potions;

namespace TacticalRequests;

[HarmonyPatch(typeof(NPotionPopup), nameof(NPotionPopup._Ready))]
internal static class PotionPopupLayer
{
    internal static Rect2 BeltRect(Control relativeTo)
    {
        if (NRun.Instance?.GlobalUi?.TopBar?.PotionContainer is not { } belt || !belt.IsVisibleInTree()) return default;
        var transform = relativeTo.GetGlobalTransformWithCanvas().AffineInverse() * belt.GetGlobalTransformWithCanvas();
        return transform * new Rect2(Vector2.Zero, belt.Size);
    }

    static void Postfix(NPotionPopup __instance)
    {
        // HoverTipBounds owns the stock effect text. Removing it from the tree dismisses that text.
        var menu = __instance.GetNodeOrNull<Control>("%Container");
        if (menu == null) return;
        var layer = new CanvasLayer { Name = "TacticalPotionPriority", Layer = 30 };
        __instance.AddChild(layer);
        var bounds = new Control { Name = "PopupBounds", Size = __instance.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(bounds);
        menu.Reparent(bounds, false);
        void FollowPopup()
        {
            layer.Transform = __instance.GetGlobalTransformWithCanvas();
            layer.Visible = __instance.IsVisibleInTree();
            bounds.Size = __instance.Size;
        }
        FollowPopup();
        var tree = __instance.GetTree();
        tree.ProcessFrame += FollowPopup;
        __instance.TreeExiting += () => tree.ProcessFrame -= FollowPopup;
    }
}

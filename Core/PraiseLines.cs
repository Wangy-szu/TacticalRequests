namespace TacticalRequests.Core;

internal static class PraiseLines
{
    // Indices are part of the multiplayer chat format.
    internal static IReadOnlyList<string> All { get; } =
        Array.AsReadOnly(new[] { "你打得太好了！", "这手漂亮！", "救得及时！", "配合得好！" });
}

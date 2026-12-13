using Godot;
using HarmonyLib;
using System.Reflection;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Entities.Multiplayer;

namespace TacticalRequests;

internal static class NativeSlLoad
{
    internal static INetGameService? PreservedConnection;
    internal static bool BlockInput;
    internal static async Task Execute(SerializableRun save, INetGameService connection)
    {
        // Build the state before destroying the running scene. No save file is replaced here.
        var restored = RunState.FromSerializable(save);
        var game = NGame.Instance ?? throw new InvalidOperationException("Game unavailable");
        var manager = RunManager.Instance;
        using var loading = new NetLoadingHandle(connection);
        await game.Transition.FadeOut();
        PreservedConnection = connection;
        try { manager.CleanUp(graceful: false); }
        finally { PreservedConnection = null; }
        // Normal cleanup relies on disconnection to discard these handlers. A preserved transport needs explicit disposal.
        manager.InputSynchronizer.Dispose();
        manager.CombatStateSynchronizer.Dispose();
        manager.EventSynchronizer.Dispose();
        manager.OneOffSynchronizer.Dispose();
        if (manager.MerchantSynchronizer is IDisposable merchant) merchant.Dispose();
        if (connection.Type == NetGameType.Singleplayer) await manager.SetUpSavedSingleplayer(restored, save);
        else
        {
            var listener = DispatchProxy.Create<ILoadRunLobbyListener, NativeSlLobbyListener>();
            var lobby = new LoadRunLobby(connection, listener, save);
            foreach (var player in restored.Players)
                lobby.Players.Add(new LoadRunLobbyPlayer { id = player.NetId, isReady = true, isModded = true });
            // Dispose only lobby handlers; its input synchronizer is handed to RunManager.
            lobby.CleanUp(disconnectSession: false);
            await manager.SetUpSavedMultiplayer(restored, lobby);
        }
        await game.LoadRun(restored, save.PreFinishedRoom);
        manager.ActionExecutor.Pause();
        await game.Transition.FadeIn();
    }
}

public class NativeSlLobbyListener : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.ReturnType == typeof(Task<bool>) ? Task.FromResult(true) : targetMethod?.ReturnType == typeof(Task) ? Task.CompletedTask : null;
}

[HarmonyPatch]
internal static class PreserveNativeSlConnection
{
    static IEnumerable<MethodBase> TargetMethods() => new[] { typeof(NetHostGameService), typeof(NetClientGameService), typeof(NetSingleplayerGameService) }
        .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        .Where(method => method.Name == "Disconnect" && method.GetParameters().Length > 0).Distinct();
    static bool Prefix(object __instance) => !ReferenceEquals(__instance, NativeSlLoad.PreservedConnection);
}

[HarmonyPatch(typeof(NGame), nameof(NGame._Input))]
internal static class BlockNativeSlGameInput
{
    static bool Prefix(NGame __instance) { if (!NativeSlLoad.BlockInput) return true; __instance.GetViewport().SetInputAsHandled(); return false; }
}
[HarmonyPatch(typeof(NCombatUi), nameof(NCombatUi._Input))]
internal static class BlockNativeSlCombatInput
{
    static bool Prefix(NCombatUi __instance) { if (!NativeSlLoad.BlockInput) return true; __instance.GetViewport().SetInputAsHandled(); return false; }
}

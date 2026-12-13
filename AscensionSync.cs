using Godot;
using HarmonyLib;
using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using TacticalRequests.Core;

namespace TacticalRequests;

internal static class AscensionSync
{
    private static readonly object gate = new();
    private static bool syncing;

    internal static void Synchronize(SaveManager manager)
    {
        lock (gate)
        {
            if (syncing || !manager.IsProfileInitialized) return;
            syncing = true;
            try { Apply(manager); }
            catch (Exception error) { GD.PushWarning("[TacticalRequests] Ascension sync deferred: " + error.Message); }
            finally { syncing = false; }
        }
    }

    private static JsonObject Parse(string? text) => JsonNode.Parse(text ?? throw new InvalidDataException("Progress file is missing."))?.AsObject()
        ?? throw new InvalidDataException("Progress file is empty.");

    private static JsonObject? Read(ISaveStore store, string path)
    {
        var result = store.FileExists(path) ? Parse(store.ReadFile(path)) : null;
        string? remoteText = null;
        if (store is CloudSaveStore cloud)
        {
            try { if (cloud.CloudStore.FileExists(path)) remoteText = cloud.CloudStore.ReadFile(path); }
            catch (Exception error) { GD.PushWarning("[TacticalRequests] Reading local progress while Steam is unavailable: " + error.Message); }
            if (remoteText != null)
            {
                var remote = Parse(remoteText);
                result = result == null ? remote : AscensionMerge.Merge(result, remote).First;
            }
        }
        return result;
    }

    private static void Apply(SaveManager manager)
    {
        var store = (ISaveStore?)typeof(SaveManager).GetField("_saveStore", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(manager)
            ?? throw new MissingFieldException("SaveManager storage is unavailable.");
        var local = store is CloudSaveStore cloud ? cloud.LocalStore : store;
        if (store is CloudSaveStore configuredCloud && !configuredCloud.CloudStore.HasUserEnabledCloudSync()) store = local;
        string normalPath = ProgressSaveManager.GetProgressPathForProfile(manager.CurrentProfileId, false);
        string moddedPath = ProgressSaveManager.GetProgressPathForProfile(manager.CurrentProfileId, true);
        var before = new[] { normalPath, moddedPath }.ToDictionary(path => path, path => store.FileExists(path) ? store.ReadFile(path) : null);
        bool modded = UserDataPathProvider.IsRunningModded;
        string peerPath = modded ? normalPath : moddedPath;
        var peer = Read(store, peerPath);
        if (peer == null) return;
        var serializable = manager.Progress.ToSerializable();
        serializable.SchemaVersion = manager.GetLatestSchemaVersion<SerializableProgress>();
        var active = Parse(JsonSerializationUtility.ToJson(serializable));
        var recordedActive = Read(store, modded ? moddedPath : normalPath);
        var mergedActive = recordedActive == null ? active : AscensionMerge.Merge(active, recordedActive).First;
        var normal = modded ? peer : mergedActive;
        var modified = modded ? mergedActive : peer;
        string checkpointPath = $"tactical_requests/ascension/profile{manager.CurrentProfileId}.json";
        JsonObject? checkpoint = null;
        if (local.FileExists(checkpointPath))
        {
            checkpoint = Parse(local.ReadFile(checkpointPath));
            if (checkpoint["pending"]?.GetValue<bool>() == true
                && JsonNode.DeepEquals(normal["unique_id"], checkpoint["normal"]?["unique_id"])
                && JsonNode.DeepEquals(modified["unique_id"], checkpoint["modded"]?["unique_id"]))
            {
                normal = AscensionMerge.Merge(normal, checkpoint["normal"]!.AsObject()).First;
                modified = AscensionMerge.Merge(modified, checkpoint["modded"]!.AsObject()).First;
            }
        }
        var merged = AscensionMerge.Merge(normal, modified);
        var writes = new[] { (Path: normalPath, Data: merged.First), (Path: moddedPath, Data: merged.Second) };
        bool Changed((string Path, JsonObject Data) item)
        {
            if (!store.FileExists(item.Path) || !JsonNode.DeepEquals(Parse(store.ReadFile(item.Path)), item.Data)) return true;
            if (store is not CloudSaveStore cloudStore) return false;
            try { return !cloudStore.CloudStore.FileExists(item.Path) || !JsonNode.DeepEquals(Parse(cloudStore.CloudStore.ReadFile(item.Path)), item.Data); }
            catch { return true; }
        }
        bool memoryChanged = !JsonNode.DeepEquals(active, modded ? merged.Second : merged.First);
        if (!memoryChanged && !writes.Any(Changed))
        {
            if (checkpoint?["pending"]?.GetValue<bool>() == true)
            {
                checkpoint["pending"] = false;
                local.WriteFile(checkpointPath, checkpoint.ToJsonString());
            }
            return;
        }
        string backupDir = "tactical_requests/ascension/backups";
        local.CreateDirectory(backupDir);
        string stamp = Guid.NewGuid().ToString("N");
        foreach (var item in writes)
            if (local.FileExists(item.Path)) local.WriteFile(backupDir + "/" + stamp + (item.Path == normalPath ? "-normal.json" : "-modded.json"), local.ReadFile(item.Path)!);
        var intent = new JsonObject { ["pending"] = true, ["normal"] = merged.First.DeepClone(), ["modded"] = merged.Second.DeepClone() };
        local.WriteFile(checkpointPath, intent.ToJsonString());
        ApplyToMemory(manager, modded ? merged.Second : merged.First);
        foreach (var item in writes)
        {
            string? current = store.FileExists(item.Path) ? store.ReadFile(item.Path) : null;
            if (current != before[item.Path]) throw new IOException("Progress changed during synchronization; retry pending.");
            if (Changed(item)) store.WriteFile(item.Path, item.Data.ToJsonString());
            if (!JsonNode.DeepEquals(Parse(store.ReadFile(item.Path)), item.Data)) throw new IOException("Local progress sync verification failed.");
            if (store is CloudSaveStore cloudStore && !JsonNode.DeepEquals(Parse(cloudStore.CloudStore.ReadFile(item.Path)), item.Data))
                throw new IOException("Steam progress sync is pending.");
        }
        intent["pending"] = false;
        local.WriteFile(checkpointPath, intent.ToJsonString());
        GD.Print("[TacticalRequests] Higher unlocked ascensions synchronized for profile " + manager.CurrentProfileId);
    }

    private static void ApplyToMemory(SaveManager manager, JsonObject data)
    {
        foreach (var character in ModelDb.AllCharacters.Where(character => character.GetType().Assembly == typeof(CharacterModel).Assembly))
        {
            var record = data["character_stats"]?.AsArray().OfType<JsonObject>().FirstOrDefault(item => item["id"]?.GetValue<string>() == character.Id.ToString());
            if (record == null || !AscensionMerge.Characters.TryGetValue(character.Id.ToString(), out var epochId)) continue;
            var stats = manager.Progress.GetOrCreateCharacterStats(character.Id);
            stats.MaxAscension = Math.Max(stats.MaxAscension, record["max_ascension"]?.GetValue<int>() ?? 0);
        }
        foreach (string epochId in AscensionMerge.Characters.Values.Concat(AscensionMerge.ModeEpochs))
        {
            var epoch = data["epochs"]?.AsArray().OfType<JsonObject>().FirstOrDefault(item => item["id"]?.GetValue<string>() == epochId);
            if (epoch != null)
            {
                var state = Enum.Parse<EpochState>(epoch["state"]!.GetValue<string>().Replace("_", ""), true);
                var current = manager.Progress.Epochs.FirstOrDefault(item => item.Id == epochId);
                if (current == null || current.State != state)
                {
                    manager.Progress.ObtainEpochOverride(epochId, state);
                    manager.Progress.Epochs.First(item => item.Id == epochId).ObtainDate = epoch["obtain_date"]?.GetValue<long>() ?? 0;
                }
            }
        }
        manager.Progress.MaxMultiplayerAscension = Math.Max(manager.Progress.MaxMultiplayerAscension, data["max_multiplayer_ascension"]?.GetValue<int>() ?? 0);
        manager.Progress.MaxBlitzAscension = Math.Max(manager.Progress.MaxBlitzAscension, data["max_blitz_ascension"]?.GetValue<int>() ?? 0);
    }
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.InitProgressData))]
internal static class SyncAscensionOnLoad
{
    static void Postfix(SaveManager __instance) => AscensionSync.Synchronize(__instance);
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.UpdateProgressWithRunData))]
internal static class SyncAscensionAfterRun
{
    static void Postfix(SaveManager __instance) => AscensionSync.Synchronize(__instance);
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.RevealEpoch))]
internal static class SyncAscensionUnlock
{
    static void Postfix(SaveManager __instance) => AscensionSync.Synchronize(__instance);
}

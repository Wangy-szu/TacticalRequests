using System.Text.Json.Nodes;

namespace TacticalRequests.Core;

internal static class AscensionMerge
{
    internal static readonly IReadOnlyDictionary<string, string> Characters = new Dictionary<string, string>
    {
        ["CHARACTER.IRONCLAD"] = "IRONCLAD4_EPOCH",
        ["CHARACTER.SILENT"] = "SILENT4_EPOCH",
        ["CHARACTER.REGENT"] = "REGENT4_EPOCH",
        ["CHARACTER.NECROBINDER"] = "NECROBINDER4_EPOCH",
        ["CHARACTER.DEFECT"] = "DEFECT4_EPOCH",
        ["CHARACTER.FOOL"] = "FOOL4_EPOCH"
    };
    internal static readonly string[] ModeEpochs = ["BLITZ_EPOCH", "DREAD_EPOCH", "DAILY_RUN_EPOCH", "CUSTOM_AND_SEEDS_EPOCH"];
    private static readonly string[] epochStates = ["none", "no_slot", "not_obtained", "obtained_no_slot", "obtained", "revealed"];

    internal static (JsonObject First, JsonObject Second) Merge(JsonObject first, JsonObject second)
    {
        if (first["schema_version"]?.GetValue<int>() != second["schema_version"]?.GetValue<int>()
            || first["schema_version"] == null) throw new InvalidDataException("Progress schema versions differ.");
        var a = (JsonObject)first.DeepClone();
        var b = (JsonObject)second.DeepClone();
        foreach (var character in Characters)
        {
            var left = Find(a, "character_stats", character.Key);
            var right = Find(b, "character_stats", character.Key);
            int highest = Math.Max(Level(left, "max_ascension"), Level(right, "max_ascension"));
            SetCharacter(a, left, character.Key, highest);
            SetCharacter(b, right, character.Key, highest);
            var leftEpoch = Find(a, "epochs", character.Value);
            var rightEpoch = Find(b, "epochs", character.Value);
            int leftState = EpochState(leftEpoch), rightState = EpochState(rightEpoch);
            if (rightState > leftState) CopyEpoch(a, leftEpoch, rightEpoch!);
            if (leftState > rightState) CopyEpoch(b, rightEpoch, leftEpoch!);
        }
        int multiplayer = Math.Max(Level(a, "max_multiplayer_ascension"), Level(b, "max_multiplayer_ascension"));
        if (multiplayer > Level(a, "max_multiplayer_ascension")) a["max_multiplayer_ascension"] = multiplayer;
        if (multiplayer > Level(b, "max_multiplayer_ascension")) b["max_multiplayer_ascension"] = multiplayer;
        int blitz = Math.Max(Level(a, "max_blitz_ascension", 5), Level(b, "max_blitz_ascension", 5));
        if (blitz > Level(a, "max_blitz_ascension", 5)) a["max_blitz_ascension"] = blitz;
        if (blitz > Level(b, "max_blitz_ascension", 5)) b["max_blitz_ascension"] = blitz;
        foreach (string id in ModeEpochs)
        {
            var left = Find(a, "epochs", id); var right = Find(b, "epochs", id);
            int firstState = EpochState(left), secondState = EpochState(right);
            if (secondState > firstState) CopyEpoch(a, left, right!);
            if (firstState > secondState) CopyEpoch(b, right, left!);
        }
        return (a, b);
    }

    private static int Level(JsonObject? data, string key, int maximum = 10)
    {
        int value = data?[key]?.GetValue<int>() ?? 0;
        if (value < 0 || value > maximum) throw new InvalidDataException("Invalid unlocked ascension.");
        return value;
    }
    private static JsonObject? Find(JsonObject root, string field, string id)
    {
        if (root[field] == null) return null;
        var array = root[field] as JsonArray ?? throw new InvalidDataException("Invalid progress collection.");
        var matches = array.OfType<JsonObject>().Where(item => item["id"]?.GetValue<string>() == id).ToArray();
        if (array.Any(item => item is not JsonObject) || matches.Length > 1) throw new InvalidDataException("Invalid progress records.");
        return matches.FirstOrDefault();
    }
    private static void SetCharacter(JsonObject root, JsonObject? record, string id, int highest)
    {
        if (highest <= Level(record, "max_ascension")) return;
        if (record == null)
        {
            record = new JsonObject { ["id"] = id };
            root["character_stats"] ??= new JsonArray();
            root["character_stats"]!.AsArray().Add(record);
        }
        record["max_ascension"] = highest;
    }
    private static int EpochState(JsonObject? epoch)
    {
        if (epoch == null) return -1;
        int state = Array.IndexOf(epochStates, epoch["state"]?.GetValue<string>());
        if (state < 0) throw new InvalidDataException("Invalid ascension epoch state.");
        return state;
    }
    private static void CopyEpoch(JsonObject root, JsonObject? previous, JsonObject source)
    {
        root["epochs"] ??= new JsonArray();
        var epochs = root["epochs"]!.AsArray();
        if (previous == null) epochs.Add(source.DeepClone());
        else epochs[epochs.IndexOf(previous)] = source.DeepClone();
    }
}

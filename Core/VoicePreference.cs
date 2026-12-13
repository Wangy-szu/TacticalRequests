using System.Text.Json;

namespace TacticalRequests.Core;

internal sealed class VoicePreference
{
    private readonly string path;
    internal VoiceChoice Current { get; private set; }

    internal VoicePreference(string path)
    {
        this.path = path;
        try
        {
            if (!File.Exists(path)) return;
            var saved = JsonSerializer.Deserialize<VoiceChoice>(File.ReadAllText(path));
            if (Enum.IsDefined(saved)) Current = saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { /* A missing or unreadable preference uses the seat default. */ }
    }

    internal bool TrySet(VoiceChoice choice)
    {
        if (!Enum.IsDefined(choice)) return false;
        if (choice == Current) return true;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(choice));
            File.Move(temporary, path, overwrite: true);
            Current = choice;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

namespace TacticalRequests.Core;

// Persisted settings and multiplayer packets share these IDs. Sound banks are zero-based.
public enum VoiceChoice : byte { Automatic = 0, YoungFemale = 1, OlderMale = 2, MatureFemale = 3, YoungMale = 4 }

internal static class VoiceChoices
{
    internal static int ResolveSlot(this VoiceChoice choice, int seat) => choice switch
    {
        >= VoiceChoice.YoungFemale and <= VoiceChoice.YoungMale => (int)choice - 1,
        _ => Math.Clamp(seat, 0, 3)
    };
}

// Preserve the voice in use when each participant spoke, including on later snapshots.
public sealed class RequestVoices
{
    public VoiceChoice Author { get; set; }
    public Dictionary<ulong, VoiceChoice> Replies { get; set; } = new();

    internal void SetReply(ulong peer, VoiceChoice choice)
    {
        if (choice == VoiceChoice.Automatic) Replies.Remove(peer);
        else Replies[peer] = choice;
    }

    internal bool ValidFor(Dictionary<ulong, Reply> replies) => Enum.IsDefined(Author)
        && Replies != null && Replies.Count <= replies.Count
        && Replies.All(pair => replies.ContainsKey(pair.Key) && Enum.IsDefined(pair.Value));
}

namespace TacticalRequests.Core;

public sealed class SlCommitGate
{
    private readonly HashSet<ulong> members, ready = [], loaded = [];
    private readonly string token, hash;
    private int phase;
    public SlCommitGate(IEnumerable<ulong> members, string token, string hash)
    {
        this.members = members.ToHashSet(); this.token = token; this.hash = hash;
        if (this.members.Count is < 1 or > 4 || token.Length != 32 || !token.All(Uri.IsHexDigit) || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid SL barrier");
    }
    public bool Ready(ulong sender, string token, string hash) => phase == 0 && this.token == token && this.hash == hash && members.Contains(sender) && ready.Add(sender);
    public bool Commit()
    { if (phase != 0 || !ready.SetEquals(members)) return false; phase = 1; return true; }
    public bool Loaded(ulong sender, string token, string hash) => phase == 1 && this.token == token && this.hash == hash && members.Contains(sender) && loaded.Add(sender);
    public bool Finish()
    { if (phase != 1 || !loaded.SetEquals(members)) return false; phase = 2; return true; }
    public void Cancel() => phase = 3;
}

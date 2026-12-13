using System.Text.Json;
using TacticalRequests.Core;

internal static class VoiceChoiceChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var choices = Enum.GetValues<VoiceChoice>();
        foreach (var seat in Enumerable.Range(0, 4))
        {
            check(VoiceChoice.Automatic.ResolveSlot(seat) == seat, $"automatic voice uses seat {seat + 1}");
            check(choices.Skip(1).Select(c => c.ResolveSlot(seat)).SequenceEqual(new[] { 0, 1, 2, 3 }),
                $"all four voices are available in seat {seat + 1}");
        }
        var directory = Directory.CreateTempSubdirectory("tactical-voice-");
        var path = Path.Combine(directory.FullName, "preference.json");
        try
        {
            var local = new VoicePreference(path);
            check(local.Current == VoiceChoice.Automatic, "fresh installation follows seat");
            foreach (var choice in choices.Skip(1).Append(VoiceChoice.Automatic))
                check(local.TrySet(choice) && new VoicePreference(path).Current == choice, $"new session restores {choice}");
            File.WriteAllText(path, "{");
            check(new VoicePreference(path).Current == VoiceChoice.Automatic, "damaged local preference recovers automatic");
            File.WriteAllText(path, "99");
            check(new VoicePreference(path).Current == VoiceChoice.Automatic, "unknown saved voice recovers automatic");
            var blocked = new VoicePreference(Path.Combine(path, "missing.json"));
            check(!blocked.TrySet(VoiceChoice.MatureFemale) && blocked.Current == VoiceChoice.Automatic, "failed save keeps the active preference");
        }
        finally { File.Delete(path); directory.Delete(); }

        var players = new HashSet<ulong> { 1, 2, 3 };
        var targets = new Dictionary<uint, Target> { [7] = new(7, false, true, 0, 0, 0) };
        var board = new Board();
        var create = new Command(Operation.Create, 0, Need.Focus, 7, default, Voice: VoiceChoice.YoungMale);
        check(!board.Apply(1, create with { Voice = (VoiceChoice)99 }, players, targets, 0), "unknown wire voice rejected");
        check(board.Apply(1, create, players, targets, 0), "first focus accepts sender voice");
        var first = board.Requests.Single();
        var reply = new Command(Operation.RespondGroup, first.Id, default, 0, Reply.Take, Voice: VoiceChoice.YoungMale);
        check(board.Apply(2, reply, players, targets, 1) && first.Author == 1 && first.Voices.Author == VoiceChoice.YoungMale
            && first.Voices.Replies[2] == first.Voices.Author, "same voice preserves separate author and responder identities");
        check(board.Apply(3, create with { Voice = VoiceChoice.OlderMale }, players, targets, 2)
            && board.Requests[1].Voices.Author == VoiceChoice.OlderMale && board.Requests[1].Voices.Replies[2] == VoiceChoice.YoungMale,
            "group inherits existing responder's voice without replacing next author's voice");
        check(!board.Apply(2, reply with { Voice = VoiceChoice.MatureFemale }, players, targets, 3)
            && first.Voices.Replies[2] == VoiceChoice.YoungMale, "changed setting does not rewrite an earlier reply");
        check(board.Apply(2, reply with { Reply = Reply.Wait, Voice = VoiceChoice.Automatic }, players, targets, 4)
            && board.Requests.All(r => !r.Voices.Replies.ContainsKey(2)), "switching to automatic applies on next changed reply");
        board.Apply(2, reply, players, targets, 5);
        var restored = JsonSerializer.Deserialize<List<Request>>(JsonSerializer.Serialize(board.Requests))!;
        check(SnapshotValidation.IsValid(restored) && restored.All(r => r.Voices.Replies[2] == VoiceChoice.YoungMale),
            "snapshot round trip preserves each responder's voice");
        restored[0].Voices.Replies[99] = VoiceChoice.MatureFemale;
        check(!SnapshotValidation.IsValid(restored), "snapshot rejects voice assigned to absent responder");
        restored[0].Voices.Replies.Remove(99);
        restored[0].Voices.Author = (VoiceChoice)80;
        check(!SnapshotValidation.IsValid(restored), "snapshot rejects invalid author voice");
        players.Remove(2);
        check(board.Observe(targets, players, true) && board.Requests.All(r => !r.Voices.Replies.ContainsKey(2)),
            "disconnect removes only the departing responder's choice");
    }
}

using TacticalRequests.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

int checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); checks++; }
var peers = new HashSet<ulong> { 1, 2, 3 };
var focusWait = new SpokenRequest(Need.Focus, "帝王蟹", Response: Reply.Wait);
Check(focusWait.Words("青禾", null) == "青禾想想。", "short reply names its speaker for one focus target");
Check((focusWait with { SeveralFocusTargets = true }).Words("青禾", null) == "青禾考虑集火帝王蟹。", "competing focus targets retain the target name in speech");
Check(focusWait.Words(null, null) == "我想想。", "missing nicknames yield an ordinary first-person reply");
foreach (var kind in Enum.GetValues<Need>())
{
    var line = new SpokenRequest(kind, "帝王蟹", "火焰药水");
    var variants = new[] { line, line with { Response = Reply.Take }, line with { Response = Reply.Wait }, line with { Response = Reply.Cannot } };
    string[] phrases = variants.Select(v => v.Words("松风", "青禾")).ToArray();
    Check(phrases.All(p => p.StartsWith("松风", StringComparison.Ordinal) && !new[] { "可以吗", "能不能", "帮一下", "吧", "交给" }.Any(p.Contains))
        && phrases.Distinct().Count() == 4, $"concise named announcement and distinct reply meanings for {kind}");
}
var slSpeech = new SpokenRequest(Need.RequestSl, Response: Reply.Cannot);
Check(slSpeech.Words("青禾", null) == "青禾想打打看。" && (slSpeech with { OutsideCombat = true }).Words("青禾", null) == "青禾想留这次结果。", "combat and reward SL keep distinct third votes");
var enemyItemSpeech = new SpokenRequest(Need.EnemyPotion, "帝王蟹", "火焰药水");
Check(enemyItemSpeech.Words("松风", "青禾") == "松风叫青禾对帝王蟹用火焰药水。"
    && (enemyItemSpeech with { Response = Reply.Take }).Words("青禾", null) == "青禾对帝王蟹用火焰药水。", "item call and reply preserve requester, holder, enemy, and item");
Check(new SpokenRequest(Need.CardSupport, Item: " ").Words(null, null) == "我求用这张牌。", "unknown names and blank items yield a complete short line");
var targets = new Dictionary<uint, Target> { [10] = new(10, false, true, 0, 0, 0), [20] = new(20, true, true, 0, 0, 5, 1) };
var board = new Board();
Command Create(Need n, uint t) => new(Operation.Create, 0, n, t, default);
Command Respond(int id, Reply r) => new(Operation.Respond, id, default, 0, r);
Check(!board.Apply(99, Create(Need.Weak, 10), peers, targets, 0), "non-member rejected");
Check(!board.Apply(1, Create(Need.Block, 10), peers, targets, 0), "block requires ally");
Check(!board.Apply(1, Create(Need.Weak, 20), peers, targets, 0), "debuff requires enemy");
Check(board.Apply(1, Create(Need.Vulnerable, 10), peers, targets, 0), "targeted request");
int id = board.Requests.Single().Id;
Check(!board.Apply(1, Create(Need.Vulnerable, 10), peers, targets, 2), "duplicate suppressed");
Check(!board.Apply(1, Create(Need.Weak, 10), peers, targets, 0.5), "spam limited");
Check(board.Apply(2, Respond(id, Reply.Cannot), peers, targets, 2), "cannot recorded");
Check(board.Requests[0].Status == Status.Open, "one refusal does not reject for team");
Check(board.Apply(3, Respond(id, Reply.Take), peers, targets, 2), "another teammate claims");
Check(!board.Apply(2, Respond(id, Reply.Take), peers, targets, 2), "simultaneous claim has one winner");
Check(board.Apply(3, Respond(id, Reply.Wait), peers, targets, 3), "owner can release with wait");
Check(board.Requests[0].Owner == null && board.Requests[0].Status == Status.Open, "released request reopened");
Check(board.Apply(2, Respond(id, Reply.Take), peers, targets, 3), "new owner accepts");
Check(!board.Apply(3, new(Operation.Cancel, id, default, 0, default), peers, targets, 3), "only author may cancel");
Check(!board.Observe(targets, peers, true), "no false completion before debuff");
targets[10] = targets[10] with { Vulnerable = 2 };
Check(!board.Observe(targets, peers, true), "debuff totals alone do not prove teammate contribution");
Check(board.RecordEnemyResult(2, 10, Need.Vulnerable) && board.Requests[0].Status == Status.Done, "teammate debuff application completes");
Check(!board.Apply(3, Respond(id, Reply.Take), peers, targets, 4), "completed request immutable");
Check(board.Apply(1, Create(Need.Block, 20), peers, targets, 4), "ally block request");
var block = board.Requests.Last();
Check(!board.Observe(targets, peers, true) && block.Status == Status.Open, "existing block not completion");
targets[20] = targets[20] with { Block = 9 };
Check(board.Observe(targets, peers, true) && block.Status == Status.Done, "new block completes");
board.Apply(1, Create(Need.Weak, 10), peers, targets, 6);
var weak = board.Requests.Last();
board.Apply(2, Respond(weak.Id, Reply.Take), peers, targets, 6);
peers.Remove(2);
Check(board.Observe(targets, peers, true) && weak.Owner == null, "disconnect releases claim");
Check(board.Observe(targets, peers, false) && weak.Status == Status.Expired, "enemy turn expires requests");
board.Clear();
board.Apply(1, Create(Need.Weak, 10), peers, targets, 7);
Check(board.Requests[0].Id > weak.Id, "round clear never reuses request ids");
targets[10] = targets[10] with { Alive = false };
Check(board.Observe(targets, peers, true) && board.Requests[0].Status == Status.Expired, "dead target expires");
var snapshot = JsonSerializer.Deserialize<List<Request>>(JsonSerializer.Serialize(board.Requests))!;
Check(snapshot[0].Id == board.Requests[0].Id && snapshot[0].Status == Status.Expired, "snapshot roundtrip");
board.Clear(); targets[10] = targets[10] with { Alive = true };
for (int i = 0; i < 20; i++)
{
    board.Apply(1, Create(Need.Weak, 10), peers, targets, 10 + i * 2);
    board.Apply(1, new(Operation.Cancel, board.Requests.Last().Id, default, 0, default), peers, targets, 10 + i * 2);
}
Check(board.Requests.Count == Board.Limit, "bounded history");
board.Clear(); peers.Add(2);
Check(!board.Apply(2, Create(Need.Block, 20), peers, targets, 100), "cannot request support for another player");
Check(board.Apply(1, Create(Need.Draw, 20), peers, targets, 100), "self draw request accepted");
var draw = board.Requests.Last();
Check(!board.Observe(targets, peers, true), "coordination requests never auto-complete on unrelated block");
Check(!board.Apply(2, new(Operation.Complete, draw.Id, default, 0, default), peers, targets, 101), "only author confirms satisfaction");
Check(board.Apply(1, new(Operation.Complete, draw.Id, default, 0, default), peers, targets, 101), "manual completion for draw request");
board.Apply(1, Create(Need.Focus, 10), peers, targets, 102);
var focus = board.Requests.Last();
Check(board.Apply(2, Respond(focus.Id, Reply.Take), peers, targets, 102) && board.Apply(3, Respond(focus.Id, Reply.Take), peers, targets, 102), "focus permits multiple participants");
Check(focus.Owner == null && focus.Replies.Count == 2, "team requests do not imply sole owner");
var loadout = new WheelLoadout();
Check(loadout.Self.Length == 8 && loadout.Enemy.SequenceEqual(new[] { Need.Focus, Need.Vulnerable, Need.Weak, Need.BreakArtifact }), "four fixed commands precede dynamic enemy slots");
loadout.Replace(true, 3, Need.Souls);
Check(loadout.Self[3] == Need.Souls && loadout.Self.Length == 8, "reserve command replaces slot");
loadout.Replace(true, 0, Need.Strength);
Check(loadout.Self[0] == Need.Strength && loadout.Self[2] == Need.RequestSl, "existing command swaps slots");
loadout.Replace(false, 0, Need.Heal);
Check(loadout.Enemy[0] == Need.Focus, "self command cannot enter enemy wheel");
loadout.Self = [Need.Block]; loadout.Validate();
Check(loadout.Self.SequenceEqual(Needs.Self), "invalid saved layout recovers defaults");
Check(Needs.Self[0] == Need.RequestSl && Needs.Self.Length == 8, "SL has first default slot");
board.Clear();
Check(board.Apply(1, Create(Need.RequestSl, 20), peers, targets, 200), "SL self request accepted");
var sl = board.Requests.Last();
Check(board.Apply(2, Respond(sl.Id, Reply.Take), peers, targets, 200) && board.Apply(3, Respond(sl.Id, Reply.Cannot), peers, targets, 200), "SL independent votes");
Check(sl.Owner == null && !board.Observe(targets, peers, true), "SL never executes or auto completes");
board.Clear();
board.Apply(1, Create(Need.Weak, 10), peers, targets, 201);
board.Apply(2, Create(Need.Weak, 10), peers, targets, 201);
var grouped = new Command(Operation.RespondGroup, board.Requests[0].Id, default, 0, Reply.Take);
Check(board.Apply(3, grouped, peers, targets, 202) && board.Requests.All(r => r.Owner == 3), "single group response claims both requests");
Check(!board.Apply(2, grouped, peers, targets, 202) && board.Requests.All(r => r.Owner == 3), "group competing claim rejected atomically");
Check(board.Apply(3, grouped with { Reply = Reply.Wait }, peers, targets, 203) && board.Requests.All(r => r.Owner == null), "group wait releases both requests");
Check(board.Apply(3, Respond(board.Requests[1].Id, Reply.Take), peers, targets, 204) && board.Requests.All(r => r.Owner == 3), "individual protocol response cannot split group ownership");
var migrated = new WheelLoadout { Self = [Need.Block, Need.Strength, Need.Draw, Need.Energy, Need.Heal, Need.Dexterity, Need.Protect, Need.BurstSupport] };
migrated.Validate();
Check(migrated.Self[0] == Need.RequestSl, "previous default upgrades to SL priority");
migrated.Replace(true, 0, Need.Souls); migrated.Validate();
Check(migrated.Self[0] == Need.Souls, "custom wheel is preserved");
Console.WriteLine($"{checks} checks passed");


Check(SnapshotValidation.IsValid(new()), "empty snapshot accepted");
Check(!SnapshotValidation.IsValid(null), "null snapshot rejected");
Check(!SnapshotValidation.IsValid(new() { null! }), "null entry rejected");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 1, Replies = null! } }), "null replies rejected");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 1 }, new() { Id = 1 } }), "duplicate ids rejected");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 0 } }), "invalid id rejected");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 1, Need = (Need)255 } }), "unknown need rejected");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 1, Status = (Status)255 } }), "unknown status rejected");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 1, Replies = new() { [2] = (Reply)255 } } }), "unknown reply rejected");
var effectsBoard = new Board();
var effectTargets = new Dictionary<uint, Target> { [10] = new(10, false, true, 2, 1, 8, Strength: 5) };
foreach (var need in new[] { Need.Vulnerable, Need.Weak, Need.ReduceStrength, Need.Amplify })
{
    effectsBoard.Clear();
    Check(!effectsBoard.RecordEnemyResult(2, 10, need), "effect before request earns no future credit " + need);
    effectsBoard.Apply(1, Create(need, 10), peers, effectTargets, 10);
    effectsBoard.Observe(effectTargets, peers, true);
    Check(effectsBoard.Requests.Single().Active, "existing state does not complete request " + need);
    Check(!effectsBoard.RecordEnemyResult(1, 10, need), "own effect does not satisfy solo request " + need);
    Check(!effectsBoard.RecordEnemyResult(2, 99, need), "wrong target does not satisfy request " + need);
    effectsBoard.Apply(2, Create(need, 10), peers, effectTargets, 10);
    effectsBoard.Apply(1, Create(Need.HoldFire, 10), peers, effectTargets, 12);
    Check(effectsBoard.RecordEnemyResult(2, 10, need), "teammate effect completes merged group " + need);
    Check(effectsBoard.Requests.Where(r => r.Need == need).All(r => r.Status == Status.Done && !r.AttackConfirmed)
        && effectsBoard.Requests.Single(r => r.Need == Need.HoldFire).Active, "completion is scoped and preserves focus marker " + need);
    Check(!effectsBoard.RecordEnemyResult(3, 10, need), "completed group ignores repeated results " + need);
}
effectsBoard.Clear();
effectsBoard.Apply(1, Create(Need.BreakBlock, 10), peers, effectTargets, 26);
Check(!effectsBoard.Observe(effectTargets, peers, true), "remaining enemy block keeps request open");
effectTargets[10] = effectTargets[10] with { Block = 0 };
Check(effectsBoard.Observe(effectTargets, peers, true), "zero enemy block completes request");
var dexterityDefault = new WheelLoadout();
Check(dexterityDefault.Self[6] == Need.Dexterity && !dexterityDefault.Self.Contains(Need.Protect), "default wheel offers dexterity instead of protect");
var oldProtectDefault = new WheelLoadout { Self = [Need.RequestSl, Need.Block, Need.Strength, Need.Draw, Need.Energy, Need.Heal, Need.Protect, Need.BurstSupport] };
oldProtectDefault.Validate();
Check(oldProtectDefault.Self.SequenceEqual(Needs.Self), "saved protect default migrates to dexterity");
Check(Needs.SelfPool.Contains(Need.Protect) && Needs.SelfPool.Distinct().Count() == Needs.SelfPool.Length, "custom protect remains valid without duplicate dexterity entries");
var focusBoard = new Board();
var focusTargets = new Dictionary<uint, Target> { [10] = new(10, false, true, 0, 0, 0), [11] = new(11, false, true, 0, 0, 0) };
focusBoard.Apply(1, Create(Need.Focus, 10), peers, focusTargets, 30);
focusBoard.Apply(1, Create(Need.Weak, 10), peers, focusTargets, 32);
focusBoard.Apply(2, Create(Need.Focus, 11), peers, focusTargets, 30);
Check(!focusBoard.RecordEnemyResult(1, 10, Need.Focus), "request author's own attack does not confirm focus");
Check(!focusBoard.RecordEnemyResult(3, 99, Need.Focus), "unrequested target does not confirm focus");
focusBoard.Apply(2, Create(Need.Focus, 10), peers, focusTargets, 32);
Check(focusBoard.RecordEnemyResult(1, 10, Need.Focus), "teammate attack completes a merged focus request");
Check(focusBoard.Requests.Where(r => r.Target == 10 && r.Need == Need.Focus).All(r => r.Status == Status.Done && r.AttackConfirmed)
    && focusBoard.Requests.Count(r => r.Active) == 2, "attack completion leaves other needs and other targets active");
Check(!focusBoard.RecordEnemyResult(3, 10, Need.Focus), "repeated attack does not complete focus twice");
var receivedFocus = System.Text.Json.JsonSerializer.Deserialize<List<Request>>(System.Text.Json.JsonSerializer.Serialize(focusBoard.Requests))!;
Check(SnapshotValidation.IsValid(receivedFocus) && receivedFocus.Count(r => r.AttackConfirmed) == 2, "snapshot round trip preserves attack confirmation");
Check(!SnapshotValidation.IsValid(new() { new() { Id = 1, Need = Need.Focus, AttackConfirmed = true } }), "open request cannot be attack-confirmed");
var music = Enum.GetValues<Reply>().ToDictionary(reply => reply, ReplyMusic.Create);
foreach (var (reply, pcm) in music)
{
    var samples = new short[pcm.Length / 2];
    for (int i = 0; i < samples.Length; i++)
        samples[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2, 2));
    Check(samples.Length == (int)(ReplyMusic.SampleRate * 2.4), reply + " music lasts 2.4 seconds");
    Check(samples[0] == 0 && samples[^1] == 0 && samples.Any(value => Math.Abs((int)value) > 1000)
        && samples.All(value => Math.Abs((int)value) < 30000), reply + " music has silent boundaries, audible notes and headroom");
    Check(pcm.SequenceEqual(ReplyMusic.Create(reply)), reply + " music generation is deterministic");
}
Check(!music[Reply.Take].SequenceEqual(music[Reply.Cannot]) && !music[Reply.Take].SequenceEqual(music[Reply.Wait])
    && !music[Reply.Cannot].SequenceEqual(music[Reply.Wait]), "reply music phrases differ");
var chatSound = ReplyMusic.CreateChat();
Check(chatSound.Length == (int)(ReplyMusic.SampleRate * 0.65) * 2 && chatSound.Any(value => value != 0), "chat sound is a short audible phrase");
Check(chatSound.SequenceEqual(ReplyMusic.CreateChat()) && music.Values.All(pcm => !pcm.SequenceEqual(chatSound)), "chat sound is deterministic and distinct from replies");
if (args.Length == 2 && args[0] == "--music-preview")
{
    Directory.CreateDirectory(args[1]);
    foreach (var (reply, pcm) in music)
    {
        using var file = new BinaryWriter(File.Create(Path.Combine(args[1], reply + ".wav")));
        file.Write("RIFF"u8); file.Write(36 + pcm.Length); file.Write("WAVEfmt "u8);
        file.Write(16); file.Write((short)1); file.Write((short)1);
        file.Write(ReplyMusic.SampleRate); file.Write(ReplyMusic.SampleRate * 2);
        file.Write((short)2); file.Write((short)16); file.Write("data"u8); file.Write(pcm.Length);
        file.Write(pcm);
    }
}
var deathTargets = new Dictionary<uint, Target> { [1] = new(1, true, false, 0, 0, 0, 1), [2] = new(2, false, true, 0, 0, 0) };
var deathBoard = new Board();
Check(deathBoard.Apply(1, Create(Need.RequestSl, 1), peers, deathTargets, 0), "dead player can request SL");
Check(!deathBoard.Observe(deathTargets, peers, true) && deathBoard.Requests.Single().Active, "SL on dead player remains active");
Check(!deathBoard.Apply(1, Create(Need.Block, 1), peers, deathTargets, 2), "dead player cannot request block");
Check(!deathBoard.Apply(2, Create(Need.RequestSl, 1), peers, deathTargets, 2), "another player cannot request SL as dead teammate");
Check(deathBoard.Apply(1, Create(Need.Focus, 2), peers, deathTargets, 2), "dead player can request focus on live enemy");
var normalProgress = JsonNode.Parse("""
{"schema_version":24,"max_multiplayer_ascension":4,"preferred_multiplayer_ascension":2,"unique_id":"normal-id","total_playtime":100,
"character_stats":[{"id":"CHARACTER.FOOL","max_ascension":1,"total_wins":1,"preferred_ascension":0},{"id":"CHARACTER.IRONCLAD","max_ascension":2,"total_wins":3},{"id":"CHARACTER.CUSTOM","max_ascension":8}],
"epochs":[{"id":"FOOL4_EPOCH","state":"revealed","obtain_date":123},{"id":"UNRELATED","state":"revealed","obtain_date":456}]}
""")!.AsObject();
var moddedProgress = JsonNode.Parse("""
{"schema_version":24,"max_multiplayer_ascension":7,"preferred_multiplayer_ascension":6,"unique_id":"modded-id","total_playtime":900,
"character_stats":[{"id":"CHARACTER.FOOL","max_ascension":0,"total_wins":0},{"id":"CHARACTER.IRONCLAD","max_ascension":10,"total_wins":25}],
"epochs":[{"id":"FOOL4_EPOCH","state":"not_obtained","obtain_date":0}]}
""")!.AsObject();
JsonObject Character(JsonObject data, string id) => data["character_stats"]!.AsArray().OfType<JsonObject>().Single(item => item["id"]!.GetValue<string>() == id);
var normalBefore = normalProgress.DeepClone();
var moddedBefore = moddedProgress.DeepClone();
var syncedProgress = AscensionMerge.Merge(normalProgress, moddedProgress);
Check(Character(syncedProgress.First,"CHARACTER.IRONCLAD")["max_ascension"]!.GetValue<int>() == 10, "sync copies higher modded character level to normal");
Check(Character(syncedProgress.Second,"CHARACTER.FOOL")["max_ascension"]!.GetValue<int>() == 1, "sync copies higher normal character level to modded");
Check(syncedProgress.First["max_multiplayer_ascension"]!.GetValue<int>() == 7 && syncedProgress.Second["max_multiplayer_ascension"]!.GetValue<int>() == 7, "sync uses already recorded multiplayer maximum");
Check(syncedProgress.First["preferred_multiplayer_ascension"]!.GetValue<int>() == 2 && syncedProgress.Second["preferred_multiplayer_ascension"]!.GetValue<int>() == 6, "sync preserves chosen room difficulties");
Check(Character(syncedProgress.First,"CHARACTER.IRONCLAD")["total_wins"]!.GetValue<int>() == 3 && Character(syncedProgress.Second,"CHARACTER.IRONCLAD")["total_wins"]!.GetValue<int>() == 25, "sync preserves independent win counts");
Check(syncedProgress.First["unique_id"]!.GetValue<string>() == "normal-id" && syncedProgress.Second["total_playtime"]!.GetValue<int>() == 900, "sync preserves profile identity and unrelated progress");
Check(JsonNode.DeepEquals(normalProgress, normalBefore) && JsonNode.DeepEquals(moddedProgress, moddedBefore), "sync planning does not mutate inputs");
Check(syncedProgress.Second["epochs"]!.AsArray().OfType<JsonObject>().Single()["state"]!.GetValue<string>() == "revealed", "sync transfers existing ascension unlock");
Check(syncedProgress.Second["epochs"]!.AsArray().OfType<JsonObject>().Single()["obtain_date"]!.GetValue<int>() == 123, "sync retains earned unlock date");
Check(syncedProgress.Second["character_stats"]!.AsArray().OfType<JsonObject>().All(item => item["id"]!.GetValue<string>() != "CHARACTER.CUSTOM"), "sync excludes foreign mod characters");
Check(syncedProgress.Second["epochs"]!.AsArray().Count == 1, "sync excludes unrelated unlocks");
var syncedAgain = AscensionMerge.Merge(syncedProgress.First, syncedProgress.Second);
Check(JsonNode.DeepEquals(syncedAgain.First, syncedProgress.First) && JsonNode.DeepEquals(syncedAgain.Second, syncedProgress.Second), "sync is idempotent");
var incompatible = (JsonObject)moddedProgress.DeepClone(); incompatible["schema_version"] = 25;
bool schemaRejected = false;
try { AscensionMerge.Merge(normalProgress,incompatible); } catch(InvalidDataException) { schemaRejected = true; }
Check(schemaRejected, "sync rejects different save schemas");
var invalidLevel = (JsonObject)moddedProgress.DeepClone(); invalidLevel["max_multiplayer_ascension"] = 99;
bool invalidRejected = false;
try { AscensionMerge.Merge(normalProgress,invalidLevel); } catch(InvalidDataException) { invalidRejected = true; }
Check(invalidRejected, "sync rejects invalid levels before writing");
var absentCharacter = (JsonObject)moddedProgress.DeepClone(); absentCharacter["character_stats"] = new JsonArray();
Check(Character(AscensionMerge.Merge(normalProgress,absentCharacter).Second,"CHARACTER.FOOL")["max_ascension"]!.GetValue<int>() == 1, "sync adds missing built-in character unlock only");
var unrelatedNormal = (JsonObject)normalProgress.DeepClone();
var unrelatedModded = (JsonObject)moddedProgress.DeepClone();
unrelatedNormal["epochs"]!.AsArray().Add(new JsonObject { ["id"]="FOOL3_EPOCH", ["state"]="revealed", ["obtain_date"]=321 });
unrelatedModded["epochs"]!.AsArray().Add(new JsonObject { ["id"]="FOOL3_EPOCH", ["state"]="not_obtained", ["obtain_date"]=0 });
Check(AscensionMerge.Merge(unrelatedNormal, unrelatedModded).Second["epochs"]!.AsArray().OfType<JsonObject>()
    .Single(epoch => epoch["id"]!.GetValue<string>() == "FOOL3_EPOCH")["state"]!.GetValue<string>() == "not_obtained", "sync leaves unrelated Fool third epoch independent");
var potionBoard = new Board();
var potionOffer = new PotionOffer(2, 0, "POTION.BLOCK_POTION");
var offers = new HashSet<PotionOffer> { potionOffer };
var potionTargets = new Dictionary<uint, Target> { [1] = new(1, true, true, 0, 0, 0, 1) };
Check(!potionBoard.Apply(1, new(Operation.Create, 0, Need.PotionSupport, 1, Reply.Take, potionOffer), peers, potionTargets, 1), "potion request requires verified inventory");
Check(potionBoard.Apply(1, new(Operation.Create, 0, Need.PotionSupport, 1, Reply.Take, potionOffer), peers, potionTargets, 2, offers), "potion request accepts current teammate offer");
Check(potionBoard.Requests.Single().Potion == potionOffer, "potion request retains exact holder slot and id");
Check(!potionBoard.Apply(1, new(Operation.Create, 0, Need.PotionSupport, 1, Reply.Take, potionOffer), peers, potionTargets, 4, offers), "duplicate potion request rejected");
Check(!SnapshotValidation.IsValid([new Request { Id = 1, Author = 1, Need = Need.PotionSupport, Potion = new(1, 0, "POTION.X") }]), "self supplied potion offer rejected in snapshot");
Check(!Board.ValidPotion(new(2, -1, "POTION.X")), "invalid potion slot rejected");
Check(potionBoard.Observe(targets, peers, true, new HashSet<PotionOffer>()) && !potionBoard.Requests.Single().Active, "removed potion expires request without claiming fulfillment");
Console.WriteLine($"{checks} total checks passed");
var slBytes = System.Text.Encoding.UTF8.GetBytes(new string('a', 50000) + "真实中文存档");
var slEncoded = SlTransfer.Encode(slBytes);
var slTransfer = new SlTransfer(slEncoded.Hash, slEncoded.Chunks.Length);
foreach (int chunk in Enumerable.Range(0, slEncoded.Chunks.Length).Reverse()) Check(slTransfer.Add(chunk, slEncoded.Chunks[chunk]), "SL accepts bounded chunks out of order");
Check(slTransfer.Decode().SequenceEqual(slBytes), "SL verifies complete compressed checkpoint");
Check(slTransfer.Add(0, slEncoded.Chunks[0]) && !slTransfer.Add(0, [1,2,3]), "SL duplicate chunks are idempotent and conflicting chunks rejected");
Check(!slTransfer.Add(-1, [1]) && !slTransfer.Add(0, new byte[8193]), "SL rejects invalid chunk indices and sizes");
var wrongHash = new SlTransfer(new string('0',64), slEncoded.Chunks.Length);
for(int chunk=0;chunk<slEncoded.Chunks.Length;chunk++) wrongHash.Add(chunk, slEncoded.Chunks[chunk]);
bool badHash = false; try { wrongHash.Decode(); } catch(InvalidDataException) { badHash = true; }
Check(badHash, "SL corrupt checkpoint cannot load");
string token = new('a',32), hash = new('b',64);
var slGate = new SlCommitGate([1UL,2UL,3UL,4UL], token, hash);
Check(!slGate.Ready(99,token,hash) && !slGate.Ready(1,new string('c',32),hash) && !slGate.Ready(1,token,new string('c',64)), "SL rejects nonmembers and stale confirmations");
slGate.Ready(1,token,hash); slGate.Ready(2,token,hash); slGate.Ready(3,token,hash);
Check(!slGate.Commit(), "SL cannot commit before every player is ready");
slGate.Ready(4,token,hash); Check(slGate.Commit() && !slGate.Commit(), "SL commits exactly once");
slGate.Loaded(4,token,hash); slGate.Loaded(1,token,hash); slGate.Loaded(2,token,hash);
Check(!slGate.Finish(), "SL waits for every loaded player"); slGate.Loaded(3,token,hash);
Check(slGate.Finish() && !slGate.Finish(), "SL resumes exactly once after full loading barrier");
var cancelledGate = new SlCommitGate([1UL],token,hash); cancelledGate.Ready(1,token,hash); cancelledGate.Cancel();
Check(!cancelledGate.Commit() && !cancelledGate.Loaded(1,token,hash), "cancelled SL never commits or resumes");
Console.WriteLine($"{checks} total checks including native SL passed");
var modeNormal = (JsonObject)normalProgress.DeepClone(); var modeModded = (JsonObject)moddedProgress.DeepClone();
modeNormal["epochs"]!.AsArray().Add(new JsonObject { ["id"]="BLITZ_EPOCH", ["state"]="revealed", ["obtain_date"]=1234 });
modeNormal["epochs"]!.AsArray().Add(new JsonObject { ["id"]="DREAD_EPOCH", ["state"]="revealed", ["obtain_date"]=2345 });
modeModded["epochs"]!.AsArray().Add(new JsonObject { ["id"]="BLITZ_EPOCH", ["state"]="not_obtained", ["obtain_date"]=0 });
modeNormal["max_blitz_ascension"] = 3; modeModded["max_blitz_ascension"] = 5; modeNormal["preferred_blitz_ascension"] = 1;
var modeMerge = AscensionMerge.Merge(modeNormal,modeModded);
Check(modeMerge.Second["epochs"]!.AsArray().OfType<JsonObject>().Single(e => e["id"]!.GetValue<string>()=="BLITZ_EPOCH")["state"]!.GetValue<string>()=="revealed", "existing Blitz mode unlock reaches modded save");
Check(modeMerge.Second["epochs"]!.AsArray().OfType<JsonObject>().Single(e => e["id"]!.GetValue<string>()=="DREAD_EPOCH")["obtain_date"]!.GetValue<int>()==2345, "existing Dread mode unlock and date reach modded save");
Check(modeMerge.First["max_blitz_ascension"]!.GetValue<int>()==5 && modeMerge.First["preferred_blitz_ascension"]!.GetValue<int>()==1, "Blitz maximum sync preserves chosen difficulty");
var badBlitz = (JsonObject)modeNormal.DeepClone(); badBlitz["max_blitz_ascension"]=6; bool rejectedBlitz=false;
try { AscensionMerge.Merge(badBlitz,modeModded); } catch(InvalidDataException) { rejectedBlitz=true; }
Check(rejectedBlitz, "Blitz sync respects native maximum of five");
Console.WriteLine($"{checks} total checks including modes passed");
var cardBoard = new Board(); var cardOffer = new CardOffer(2, 0, "CARD.HELP"); var cardOffers = new HashSet<CardOffer> { cardOffer };
Check(!cardBoard.Apply(1, new(Operation.Create,0,Need.CardSupport,1,Reply.Take,Card:cardOffer),peers,potionTargets,1), "card request requires actual playable hand verification");
Check(cardBoard.Apply(1, new(Operation.Create,0,Need.CardSupport,1,Reply.Take,Card:cardOffer),peers,potionTargets,2,cards:cardOffers), "verified teammate interaction card can be requested");
int cardRequestId=cardBoard.Requests.Single().Id;
Check(!cardBoard.Apply(3,new(Operation.Respond,cardRequestId,default,0,Reply.Take),peers,potionTargets,3,cards:cardOffers), "only actual card holder can promise the requested card");
Check(cardBoard.Apply(2,new(Operation.Respond,cardRequestId,default,0,Reply.Take),peers,potionTargets,4,cards:cardOffers), "actual card holder can accept request");
Check(cardBoard.Observe(potionTargets,peers,true,cards:new HashSet<CardOffer>()) && cardBoard.Requests.Single().Status==Status.Expired, "played or removed card expires rather than falsely completes request");
Check(!Board.ValidCard(new(2,10,"CARD.HELP")), "interaction cards respect ten card hand limit");
Console.WriteLine($"{checks} total checks including dynamic cards passed");
var enemyBoard = new Board();
var enemyTargets = new Dictionary<uint, Target>(targets);
Check(!enemyBoard.Apply(1, Create(Need.BreakArtifact, 10), peers, enemyTargets, 0), "target without artifact cannot receive a break request");
enemyTargets[10] = enemyTargets[10] with { Artifact = 2 };
Check(enemyBoard.Apply(1, Create(Need.BreakArtifact, 10), peers, enemyTargets, 1), "artifact request records actual stacks");
enemyTargets[10] = enemyTargets[10] with { Artifact = 1 };
enemyBoard.Observe(enemyTargets, peers, true);
Check(enemyBoard.Requests.Single().Active, "partial artifact removal keeps the request pending");
enemyTargets[10] = enemyTargets[10] with { Artifact = 0 };
Check(enemyBoard.Observe(enemyTargets, peers, true) && enemyBoard.Requests.Single().Status == Status.Done, "last artifact layer completes the request");
var attackOffer = cardOffer with { CombatIndex = 41 };
var attacks = new HashSet<CardOffer> { attackOffer };
var direct = Create(Need.EnemyCard, 10) with { Card = attackOffer };
Check(!enemyBoard.Apply(1, direct, peers, enemyTargets, 2), "unavailable enemy card is rejected");
Check(!enemyBoard.Apply(1, direct, peers, enemyTargets, 2, cards:new HashSet<CardOffer> { attackOffer with { CombatIndex = 42 } }), "same-name replacement card cannot inherit the request");
Check(enemyBoard.Apply(1, direct, peers, enemyTargets, 2, cards:new HashSet<CardOffer> { attackOffer with { Slot = 3 } }), "same exact card remains available after moving in the hand");
int directedId = enemyBoard.Requests.Last().Id;
Check(!enemyBoard.Apply(3, Respond(directedId, Reply.Wait), peers, enemyTargets, 3), "another player cannot answer a directed request");
Check(enemyBoard.Apply(2, Respond(directedId, Reply.Take), peers, enemyTargets, 3), "named card holder can answer");
Check(!enemyBoard.Apply(1, direct with { Target = 20 }, peers, enemyTargets, 4, cards:attacks), "enemy item cannot target a player");
Check(!enemyBoard.Apply(2, direct, peers, enemyTargets, 4, cards:attacks), "cannot request your own attack card");
Check(enemyBoard.Observe(enemyTargets, peers, true, enemyItemAvailable: _ => false) && enemyBoard.Requests.Last().Status == Status.Expired, "stale targeted offer expires");
VoiceChoiceChecks.Run(Check);
Console.WriteLine($"{checks} total checks passed");

using Godot;
using TacticalRequests.Core;

namespace TacticalRequests;

internal sealed partial class CombatPanel
{
    private void SyncRequestsToChat()
    {
        var chat = TacticalChat.Active;
        if (chat == null || state == null) return;
        string scope = $"{context}:{round}:";
        bool severalFocusTargets = displayed.Where(r => r.Active && r.Need == Need.Focus).Select(r => r.Target).Distinct().Skip(1).Any();
        foreach (var request in displayed)
        {
            string? target = state.Creatures.FirstOrDefault(creature => creature.CombatId == request.Target)?.Name;
            string? item = OfferedItemTitle(request);
            string label = RequestText(request, item);
            var speech = new SpokenRequest(request.Need, target, item, request.Card?.Provider ?? request.Potion?.Provider,
                SeveralFocusTargets: severalFocusTargets) { Voice = request.Voices.Author };
            chat.Publish(scope + request.Id, request.Author, label + " · " + (target ?? "目标"), speech);
            foreach (var reply in request.Replies)
                chat.Publish(scope + request.Id + ":" + reply.Key + ":" + reply.Value, reply.Key,
                    Needs.ReplyText(request.Need, reply.Value) + " · " + label,
                    speech with { Response = reply.Value, Voice = request.Voices.Replies.GetValueOrDefault(reply.Key) });
            if (!request.Active)
                chat.Publish(scope + request.Id + ":" + request.Status, request.Author,
                    label + " · " + (request.Status == Status.Done ? "已满足" : request.Status == Status.Expired ? "已失效" : "已撤销"));
        }
        var active = displayed.Where(request => request.Active && (request.Author == Viewer
            || (request.Potion == null || request.Potion.Provider == Viewer) && (request.Card == null || request.Card.Provider == Viewer))).OrderBy(request => request.Id).ToArray();
        var selected = active.FirstOrDefault(request => request.Id == replySelection) ?? active.FirstOrDefault();
        if (selected == null) { chat.SetPending("", Colors.White, []); return; }
        replySelection = selected.Id;
        var actions = new List<(string, Action, bool)>();
        if (active.Length > 1) actions.Add(($"切换 {Array.IndexOf(active, selected) + 1}/{active.Length}", () =>
        { replySelection = active[(Array.IndexOf(active, selected) + 1) % active.Length].Id; Render(); }, false));
        bool disabled = !CanReply();
        if (selected.Author == Viewer)
        {
            actions.Add(("撤销", () => Submit(new(Operation.Cancel, selected.Id, default, 0, default)), disabled));
            actions.Add(("已满足", () => Submit(new(Operation.Complete, selected.Id, default, 0, default)), disabled));
        }
        else foreach (var reply in Enum.GetValues<Reply>())
        {
            var captured = reply;
            actions.Add((Needs.ShortReplyText(selected.Need, reply), () => Submit(new(Needs.GroupReplies(selected.Need) ? Operation.RespondGroup : Operation.Respond,
                selected.Id, default, 0, captured)), disabled || reply == Reply.Take && (selected.Potion is { } potion && potion.Provider != Viewer
                    || selected.Card is { } card && card.Provider != Viewer)));
        }
        string targetName = state.Creatures.FirstOrDefault(creature => creature.CombatId == selected.Target)?.Name ?? "目标";
        chat.SetPending(PlayerName(selected.Author, compact: true) + " · " + RequestText(selected, OfferedItemTitle(selected)) + " → " + targetName, PlayerColor(selected.Author), actions);
    }
}

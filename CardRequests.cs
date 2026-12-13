using TacticalRequests.Core;

namespace TacticalRequests;

internal sealed partial class CombatPanel
{
    private IEnumerable<CardWheelOption> AvailableCards(ulong recipient)
    {
        var target = state?.Players.FirstOrDefault(player => player.NetId == recipient)?.Creature;
        if (target?.IsAlive != true || state == null) yield break;
        foreach (var player in state.Players.Where(player => player.NetId != recipient && player.Creature.IsAlive))
        {
            var hand = player.PlayerCombatState?.Hand.Cards;
            if (hand == null) continue;
            for (int index = 0; index < Math.Min(10, hand.Count); index++)
            {
                var card = hand[index];
                bool canHelp = card.IsValidTarget(target) || card.TargetType.ToString() is "AllAllies" or "AllPlayers";
                if (!canHelp || !card.CanPlay()) continue;
                yield return new(new CardOffer(player.NetId, index, card.Id.ToString()), $"P{PlayerIndex(player.NetId) + 1}\n{card.Title}",
                    PlayerName(player.NetId) + " · " + card.Title);
            }
        }
    }
    private HashSet<CardOffer> CardOffers(ulong player) => AvailableCards(player).Select(option => option.Offer).ToHashSet();
    private HashSet<CardOffer> AllCardOffers() => state?.Players.SelectMany(player => AvailableCards(player.NetId)).Select(option => option.Offer).ToHashSet() ?? [];
    private void PrepareCardWheel()
    {
        view.SetCards(AvailableCards(Viewer ?? net!.NetId));
        view.CardSelected = offer =>
        {
            if (CanOpenWheel() && wheelTarget?.Player?.NetId == Viewer && wheelTarget?.CombatId is uint target)
            {
                if (!CardOffers(Viewer!.Value).Contains(offer)) { SlNotice("队友手牌已变化，请重新打开交互盘"); return; }
                Submit(new(Operation.Create, 0, Need.CardSupport, target, Reply.Take, Card: offer));
            }
        };
    }
}

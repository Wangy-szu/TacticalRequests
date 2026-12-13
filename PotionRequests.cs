using Godot;
using TacticalRequests.Core;
using MegaCrit.Sts2.Core.Models;

namespace TacticalRequests;

internal sealed partial class CombatPanel
{
    private IEnumerable<PotionWheelOption> AvailablePotions(ulong recipient)
    {
        var target = state?.Players.FirstOrDefault(player => player.NetId == recipient)?.Creature;
        if (target?.IsAlive != true || state == null) yield break;
        foreach (var player in state.Players.Where(player => player.NetId != recipient && player.Creature.IsAlive))
        {
            for (int index = 0; index < player.PotionSlots.Count; index++)
            {
                var potion = player.PotionSlots[index];
                if (potion == null || !(potion.IsValidTarget(target) || potion.TargetType.ToString() is "AllAllies" or "AllPlayers")) continue;
                string title = potion.Title.GetFormattedText();
                yield return new(new PotionOffer(player.NetId, index, potion.Id.ToString()),
                    $"P{PlayerIndex(player.NetId) + 1} {title}", PlayerName(player.NetId) + " · " + title + "\n" + potion.DynamicDescription.GetFormattedText());
            }
        }
    }
    private HashSet<PotionOffer> PotionOffers(ulong player) => AvailablePotions(player).Select(option => option.Offer).ToHashSet();
    private HashSet<PotionOffer> AllPotionOffers() => state?.Players.SelectMany(player => AvailablePotions(player.NetId)).Select(option => option.Offer).ToHashSet() ?? [];
    private void PreparePotionWheel()
    {
        PrepareCardWheel();
        view.SetPotions(AvailablePotions(Viewer ?? net!.NetId));
        view.PotionSelected = offer =>
        {
            if (CanOpenWheel() && wheelTarget?.Player?.NetId == Viewer && wheelTarget?.CombatId is uint target)
                Submit(new(Operation.Create, 0, Need.PotionSupport, target, Reply.Take, offer));
        };
    }
    private string? OfferedItemTitle(Request request)
    {
        if (request.Card is { } cardOffer)
        {
            if (cardOffer.CombatIndex is uint index && MegaCrit.Sts2.Core.GameActions.Multiplayer.NetCombatCardDb.Instance.TryGetCard(index, out var exact)
                && exact?.Owner?.NetId == cardOffer.Provider && exact.Id.ToString() == cardOffer.Id) return exact.Title;
            var card = state?.Players.FirstOrDefault(player => player.NetId == cardOffer.Provider)?.PlayerCombatState?.Hand.Cards.ElementAtOrDefault(cardOffer.Slot);
            return card?.Id.ToString() == cardOffer.Id ? card.Title : null;
        }
        if (request.Potion is not { } offer) return null;
        PotionModel? potion = state?.Players.FirstOrDefault(player => player.NetId == offer.Provider)?.PotionSlots.ElementAtOrDefault(offer.Slot);
        return potion?.Id.ToString() == offer.Id ? potion.Title.GetFormattedText() : null;
    }

    private string RequestText(Request request, string? itemTitle)
    {
        if ((request.Card?.Provider ?? request.Potion?.Provider) is not { } provider) return Needs.Text(request.Need);
        return "申请 " + PlayerName(provider, compact: true) + " 的 " + (itemTitle ?? request.Card?.Id ?? request.Potion?.Id);
    }
}

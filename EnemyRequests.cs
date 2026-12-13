using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using TacticalRequests.Core;

namespace TacticalRequests;

internal sealed record EnemyWheelOption(string Holder, string Title, string Scope, CardOffer? Card = null, PotionOffer? Potion = null)
{
    internal Need Kind => Card != null ? Need.EnemyCard : Need.EnemyPotion;
    internal string Description => $"{Holder} · {(Card != null ? $"手牌第{Card.Slot + 1}张" : $"药水第{Potion!.Slot + 1}栏")} · {Title}{Scope}";
    internal bool Matches(CardOffer? card, PotionOffer? potion) => Card != null ? card != null && Card.SameCard(card) : Potion == potion;
}

internal sealed partial class CombatPanel
{
    private bool EnemyRecipientAvailable(Player player, ulong author) =>
        player.NetId != author && player.Creature.IsAlive && !CombatManager.Instance.IsPlayerReadyToEndTurn(player);

    private bool MatchesEnemy(TargetType type, Creature target, bool validSingle) => type switch
    {
        TargetType.AnyEnemy => validSingle,
        TargetType.AllEnemies => true,
        TargetType.RandomEnemy => state!.Creatures.Count(c => c.IsEnemy && c.IsAlive && c.IsHittable) == 1,
        _ => false
    };
    private bool CanOfferCard(CardModel card, Creature target) => MatchesEnemy(card.TargetType, target, card.IsValidTarget(target)) && card.CanPlay();
    private bool CanOfferPotion(PotionModel potion, Creature target) => !potion.IsQueued && potion.Usage is PotionUsage.AnyTime or PotionUsage.CombatOnly
        && MatchesEnemy(potion.TargetType, target, potion.IsValidTarget(target));

    private IEnumerable<EnemyWheelOption> EnemyOptions(ulong author, Creature? target)
    {
        if (state == null || target is not { IsEnemy: true, IsAlive: true, IsHittable: true }) yield break;
        var participants = Players();
        foreach (var player in state.Players.Where(p => participants.Contains(p.NetId) && EnemyRecipientAvailable(p, author)))
        {
            string holder = PlayerName(player.NetId, compact: true);
            var hand = player.PlayerCombatState?.Hand.Cards;
            // Alternate cards and potions so both are accessible on the first pages.
            for (int index = 0; index < Math.Max(Math.Min(10, hand?.Count ?? 0), player.PotionSlots.Count); index++)
            {
                if (hand != null && index < Math.Min(hand.Count, 10))
                {
                    var card = hand[index];
                    if (CanOfferCard(card, target) && NetCombatCardDb.Instance.TryGetCardId(card, out uint combatIndex))
                        yield return new(holder, card.Title, Scope(card.TargetType), Card: new(player.NetId, index, card.Id.ToString(), combatIndex));
                }
                if (index < player.PotionSlots.Count && player.PotionSlots[index] is { } potion && CanOfferPotion(potion, target))
                    yield return new(holder, potion.Title.GetFormattedText(), Scope(potion.TargetType), Potion: new(player.NetId, index, potion.Id.ToString()));
            }
        }
    }

    private static string Scope(TargetType type) => type switch
    {
        TargetType.AllEnemies => "（全体）", TargetType.RandomEnemy => "（场上仅此目标）", _ => ""
    };

    private bool EnemyItemAvailable(Request request)
    {
        var target = state?.Creatures.FirstOrDefault(c => c.CombatId == request.Target);
        if (target is not { IsEnemy: true, IsAlive: true, IsHittable: true }) return false;
        var player = state!.Players.FirstOrDefault(p => p.NetId == (request.Card?.Provider ?? request.Potion?.Provider));
        if (player == null || !EnemyRecipientAvailable(player, request.Author)) return false;
        if (request.Card is { CombatIndex: uint index } card)
            return NetCombatCardDb.Instance.TryGetCard(index, out var actual) && actual != null && actual.Id.ToString() == card.Id
                && player.PlayerCombatState?.Hand.Cards.Contains(actual) == true && CanOfferCard(actual, target);
        return request.Potion is { } offer && player.PotionSlots.ElementAtOrDefault(offer.Slot) is { } potion
            && potion.Id.ToString() == offer.Id && CanOfferPotion(potion, target);
    }

    private void PrepareTargetWheel()
    {
        if (wheelTarget?.IsEnemy != true) { PreparePotionWheel(); return; }
        RefreshEnemyWheel();
        view.EnemySelected = option =>
        {
            if (!CanOpenWheel() || wheelTarget is not { IsEnemy: true, CombatId: uint target } || Viewer is not { } author) return;
            if (!EnemyOptions(author, wheelTarget).Any(o => o.Matches(option.Card, option.Potion)))
            { SlNotice("队友当前无法对这只怪使用该物品。"); return; }
            Submit(new(Operation.Create, 0, option.Kind, target, default, option.Potion, option.Card));
        };
    }

    private void RefreshEnemyWheel() => view.SetEnemyOptions(EnemyOptions(Viewer ?? net!.NetId, wheelTarget),
        (int)(wheelTarget?.GetPower<ArtifactPower>()?.Amount ?? 0));
}

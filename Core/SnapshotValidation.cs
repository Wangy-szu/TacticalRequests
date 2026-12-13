namespace TacticalRequests.Core;

public static class SnapshotValidation
{
    public static bool IsValid(List<Request>? requests)
    {
        if (requests == null || requests.Count > Board.Limit) return false;
        var ids = new HashSet<int>();
        foreach (var r in requests)
        {
            if (r == null || r.Id <= 0 || !ids.Add(r.Id)
                || !Enum.IsDefined(r.Need) || !Enum.IsDefined(r.Status)
                || (Needs.UsesPotion(r.Need) ? r.Potion == null || !Board.ValidPotion(r.Potion) || r.Potion.Provider == r.Author : r.Potion != null)
                || (Needs.UsesCard(r.Need) ? r.Card == null || !Board.ValidCard(r.Card) || r.Card.Provider == r.Author : r.Card != null)
                || r.Need == Need.EnemyCard && r.Card?.CombatIndex == null
                || (r.AttackConfirmed && (r.Need != Need.Focus || r.Status != Status.Done))
                || r.Replies == null || r.Replies.Count > 16 || r.Voices?.ValidFor(r.Replies) != true
                || r.Replies.Values.Any(reply => !Enum.IsDefined(reply))) return false;
            if (Needs.IsEnemyItem(r.Need) && (r.Owner is { } owner && owner != (r.Card?.Provider ?? r.Potion?.Provider)
                || r.Replies.Keys.Any(peer => peer != (r.Card?.Provider ?? r.Potion?.Provider)))) return false;
        }
        return true;
    }
}

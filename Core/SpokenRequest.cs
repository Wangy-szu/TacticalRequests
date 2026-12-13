namespace TacticalRequests.Core;

// The wheel and chat use compact labels. Speech uses the request data and the recipient's local names.
internal readonly record struct SpokenRequest(Need Kind, string? Target = null, string? Item = null,
    ulong? Provider = null, Reply? Response = null, bool OutsideCombat = false, bool SeveralFocusTargets = false)
{
    internal VoiceChoice Voice { get; init; }
    internal string Cue => Response is { } reply ? "reply." + reply : "need." + Kind;
    internal static string Speaker(string? name) => string.IsNullOrWhiteSpace(name) ? "我" : name;

    internal string Words(string? speakerName, string? providerName)
    {
        string who = Speaker(speakerName);
        string target = string.IsNullOrWhiteSpace(Target) ? "这只怪" : Target;
        string item = string.IsNullOrWhiteSpace(Item) ? (Needs.UsesCard(Kind) ? "这张牌" : "这瓶药水") : Item;
        if (Response == Reply.Wait) return Kind switch
        {
            Need.Focus when SeveralFocusTargets => $"{who}考虑集火{target}。",
            Need.RequestSl => $"{who}暂缓读档。",
            Need.CardSupport or Need.PotionSupport or Need.EnemyCard or Need.EnemyPotion => $"{who}再看{item}。",
            _ => $"{who}想想。"
        };
        if (Response == Reply.Cannot) return Kind switch
        {
            Need.RequestSl => OutsideCombat ? $"{who}想留这次结果。" : $"{who}想打打看。",
            Need.Focus => $"{who}暂时打不了{target}。",
            Need.CardSupport or Need.PotionSupport or Need.EnemyCard or Need.EnemyPotion => $"{who}用不了{item}。",
            _ => $"{who}做不到。"
        };
        if (Response == Reply.Take) return Kind switch
        {
            Need.Focus => $"{who}跟打{target}。",
            Need.BurstTarget => $"{who}对{target}打爆发。",
            Need.HoldFire => $"{who}先不打{target}。",
            Need.Vulnerable => $"{who}给{target}挂易伤。",
            Need.Weak => $"{who}给{target}挂虚弱。",
            Need.ReduceStrength => $"{who}来降{target}的力量。",
            Need.Amplify => $"{who}给{target}上增伤。",
            Need.BreakBlock => $"{who}来破{target}的格挡。",
            Need.BreakArtifact => $"{who}来破{target}的人工。",
            Need.EnemyCard or Need.EnemyPotion => $"{who}对{target}用{item}。",
            Need.RequestSl => $"{who}同意读档。",
            Need.CardSupport or Need.PotionSupport => $"{who}来用{item}。",
            Need.Block => $"{who}来补格挡。",
            Need.Strength => $"{who}来加力量。",
            Need.Draw => $"{who}来帮抽牌。",
            Need.Energy => $"{who}来补能量。",
            Need.Heal => $"{who}来回血。",
            Need.BurstSupport => $"{who}来配合爆发。",
            Need.Dexterity => $"{who}来加敏捷。",
            Need.Protect => $"{who}来挡伤。",
            Need.GiveCards => $"{who}来给牌。",
            Need.Plasma => $"{who}来补等离子。",
            Need.Souls => $"{who}来补灵魂。",
            _ => $"{who}接了。"
        };

        return Kind switch
        {
            Need.Focus => $"{who}集火{target}！",
            Need.Vulnerable => $"{who}点{target}，挂易伤。",
            Need.Weak => $"{who}点{target}，挂虚弱。",
            Need.ReduceStrength => $"{who}点{target}，降力量。",
            Need.Amplify => $"{who}点{target}，上增伤。",
            Need.HoldFire => $"{who}喊停，先别打{target}。",
            Need.BreakBlock => $"{who}点{target}，破格挡。",
            Need.BreakArtifact => $"{who}点{target}，破人工。",
            Need.EnemyCard or Need.EnemyPotion => string.IsNullOrWhiteSpace(providerName)
                ? $"{who}点{target}，用{item}。" : $"{who}叫{providerName}对{target}用{item}。",
            Need.BurstTarget => $"{who}点{target}，打爆发！",
            Need.RequestSl => $"{who}申请读档。",
            Need.CardSupport or Need.PotionSupport => string.IsNullOrWhiteSpace(providerName)
                ? $"{who}求用{item}。" : $"{who}找{providerName}用{item}。",
            Need.Block => $"{who}要格挡。",
            Need.Strength => $"{who}要力量。",
            Need.Draw => $"{who}要抽牌。",
            Need.Energy => $"{who}要能量。",
            Need.Heal => $"{who}要治疗。",
            Need.BurstSupport => $"{who}要爆发支援。",
            Need.Dexterity => $"{who}要敏捷。",
            Need.Protect => $"{who}求挡伤。",
            Need.GiveCards => $"{who}要补手牌。",
            Need.Plasma => $"{who}要等离子。",
            Need.Souls => $"{who}要灵魂。",
            _ => $"{who}发起请求。"
        };
    }
}

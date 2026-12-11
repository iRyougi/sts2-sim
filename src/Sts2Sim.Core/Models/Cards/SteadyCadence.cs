using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;

namespace Sts2Sim.Core.Models.Cards;

/// <summary>0 费消耗技能，按当前所持旋律数抽牌并清空全部旋律；升级去掉消耗（v0.115.0 原版 <c>SteadyCadence</c>）。</summary>
public sealed class SteadyCadence : CardModel, ICardChoiceBaseValueProvider
{
    public override CardType Type => CardType.Skill;
    public override CardRarity Rarity => CardRarity.Uncommon;
    public override TargetType TargetType => TargetType.Self;
    protected override int CanonicalEnergyCost => 0;
    protected override IReadOnlyCollection<CardKeyword> CanonicalKeywords => [CardKeyword.Exhaust];
    public CardChoiceBaseValues? CardChoiceBaseValues => new();

    protected override async Task OnPlay(CardPlay cardPlay)
    {
        int cardsToDraw = MelodyCmd.MelodyCount(Owner);
        if (cardsToDraw > 0)
        {
            await CardPileCmd.Draw(CombatState!, cardsToDraw, Owner, fromHandDraw: false);
        }
        MelodyCmd.LoseAll(Owner);
    }

    protected override void OnUpgrade() => RemoveKeyword(CardKeyword.Exhaust);
}

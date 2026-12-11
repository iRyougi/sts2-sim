using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.ValueProps;

namespace Sts2Sim.Core.Models.Cards;

/// <summary>每拥有一种旋律（加基础 1 次）分别获得 5（升级 7）点格挡（v0.115.0 原版 <c>HarmonicShield</c>）。</summary>
public sealed class HarmonicShield : CardModel, ICardChoiceBaseValueProvider
{
    public override bool GainsBlock => true;
    public override CardType Type => CardType.Skill;
    public override CardRarity Rarity => CardRarity.Uncommon;
    public override TargetType TargetType => TargetType.Self;
    protected override int CanonicalEnergyCost => 1;
    private decimal Block => IsUpgraded ? 7m : 5m;
    public CardChoiceBaseValues? CardChoiceBaseValues => new(Block: (double)Block);

    protected override async Task OnPlay(CardPlay cardPlay)
    {
        int blockGains = 1 + MelodyCmd.MelodyCount(Owner);
        for (int i = 0; i < blockGains; i++)
        {
            await CreatureCmd.GainBlock(CombatState!, Owner.Creature, Block, ValueProp.Move, this, cardPlay);
        }
    }
}

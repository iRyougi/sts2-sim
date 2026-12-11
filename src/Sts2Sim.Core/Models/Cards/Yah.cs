using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Models.Powers;

namespace Sts2Sim.Core.Models.Cards;

/// <summary>施加 1 层 YahPower（每次拔除己方箭矢回 1 能量）；升级减 1 费（v0.115.0 原版 <c>Yah</c>）。</summary>
public sealed class Yah : CardModel, ICardChoiceBaseValueProvider
{
    private const int Energy = 1;

    public override CardType Type => CardType.Power;
    public override CardRarity Rarity => CardRarity.Rare;
    public override TargetType TargetType => TargetType.Self;
    protected override int CanonicalEnergyCost => 1;

    public CardChoiceBaseValues? CardChoiceBaseValues => new(Energy: Energy);

    protected override Task OnPlay(CardPlay cardPlay) =>
        PowerCmd.Apply<YahPower>(CombatState!, Owner.Creature, Energy, Owner.Creature, this);

    protected override void OnUpgrade() => ReduceEnergyCost(1);
}

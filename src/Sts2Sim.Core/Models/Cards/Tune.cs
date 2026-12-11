using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Models.Powers;

namespace Sts2Sim.Core.Models.Cards;

/// <summary>施加 8（升级 11）层 TunePower：每次首次获得 Ki 旋律后获得 Aim（v0.115.0 原版 <c>Tune</c>）。</summary>
public sealed class Tune : CardModel, ICardChoiceBaseValueProvider
{
    public override CardType Type => CardType.Power;
    public override CardRarity Rarity => CardRarity.Uncommon;
    public override TargetType TargetType => TargetType.Self;
    protected override int CanonicalEnergyCost => 2;
    private int PowerAmount => IsUpgraded ? 11 : 8;
    public CardChoiceBaseValues? CardChoiceBaseValues => new();

    protected override async Task OnPlay(CardPlay cardPlay)
    {
        await PowerCmd.Apply<TunePower>(CombatState!, Owner.Creature, PowerAmount, Owner.Creature, this);
    }
}

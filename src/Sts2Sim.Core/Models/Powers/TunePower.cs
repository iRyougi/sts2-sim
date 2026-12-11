using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Powers;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>每次首次获得 Ki 旋律后获得 AimPower（v0.115.0 原版 <c>TunePower</c>）。</summary>
public sealed class TunePower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    public override async Task AfterCardPlayed(CardPlay cardPlay)
    {
        if (ReferenceEquals(cardPlay.Card.Owner, Owner.Player) &&
            cardPlay.Card.Tags.Contains(CardTag.Ki) &&
            MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Ki))
        {
            await PowerCmd.Apply<AimPower>(Owner.CombatState!, Owner, Amount, Owner, cardSource: null);
        }
    }
}

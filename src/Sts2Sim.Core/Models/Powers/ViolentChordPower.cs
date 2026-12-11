using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Powers;
using Sts2Sim.Core.ValueProps;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>每次首次获得 Wah 旋律后对随机一名可命中敌人造成伤害（v0.115.0 原版 <c>ViolentChordPower</c>）。</summary>
public sealed class ViolentChordPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    public override async Task AfterCardPlayed(CardPlay cardPlay)
    {
        if (ReferenceEquals(cardPlay.Card.Owner, Owner.Player) &&
            cardPlay.Card.Tags.Contains(CardTag.Wah) &&
            MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Wah) &&
            Owner.CombatState is { } combatState)
        {
            Creature? target = Owner.Player!.RunState.Rng.CombatTargets.NextItem(combatState.HittableEnemies);
            if (target is not null)
            {
                await CreatureCmd.Damage(combatState, [target], Amount, ValueProp.Unpowered, Owner, null, null);
            }
        }
    }
}

using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Combat.StateDescription;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Relics;
using Sts2Sim.Core.Models.Powers;

namespace Sts2Sim.Core.Models.Relics;

/// <summary>每次集齐 Wah/Cho/Ki 三种旋律时获得 ConductorsBatonPower（v0.115.0 原版 <c>ConductorsBaton</c>）。</summary>
public sealed class ConductorsBaton : RelicModel
{
    private HashSet<int> _triggeredCompletions = new();

    public override RelicRarity Rarity => RelicRarity.Rare;

    public override Task BeforeSideTurnStart(CombatSide side, IReadOnlyList<Creature> participants)
    {
        if (participants.Contains(Owner.Creature))
        {
            _triggeredCompletions.Clear();
        }

        return Task.CompletedTask;
    }

    public override async Task AfterCardPlayed(CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner == Owner &&
            Owner.Creature.CombatState is { } combatState &&
            combatState.IsLiveCombat())
        {
            int? completion = MelodyCmd.AllMelodiesCompletion(cardPlay);
            if (completion.HasValue && _triggeredCompletions.Add(completion.Value))
            {
                Flash();
                await PowerCmd.Apply<ConductorsBatonPower>(
                    combatState, Owner.Creature, 1m, Owner.Creature, cardSource: null);
            }
        }
    }

    protected override void DeepCloneFields()
    {
        base.DeepCloneFields();
        _triggeredCompletions = new HashSet<int>(_triggeredCompletions);
    }

    internal override void AppendCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context)
    {
        builder.Append(_triggeredCompletions.Count);
        if (_triggeredCompletions.Count > 0)
        {
            int[] sorted = _triggeredCompletions.ToArray();
            Array.Sort(sorted);
            for (int i = 0; i < sorted.Length; i++)
            {
                builder.Append(sorted[i]);
            }
        }
    }
}

using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Combat.StateDescription;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Powers;
using Sts2Sim.Core.ValueProps;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>每次集齐 Wah/Cho/Ki 三种旋律后获得格挡（v0.115.0 原版 <c>LullabyPower</c>）。</summary>
public sealed class LullabyPower : PowerModel
{
    private HashSet<int> _paidCompletions = new();

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    public override Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        if (Owner.Player is { } player &&
            MelodyCmd.AllMelodiesCompletion(player) is int completion)
        {
            _paidCompletions.Add(completion);
        }
        return Task.CompletedTask;
    }

    public override Task BeforeSideTurnStart(CombatSide side, IReadOnlyList<Creature> participants)
    {
        if (participants.Contains(Owner))
        {
            _paidCompletions.Clear();
        }
        return Task.CompletedTask;
    }

    public override async Task AfterCardPlayed(CardPlay cardPlay)
    {
        if (ReferenceEquals(cardPlay.Card.Owner.Creature, Owner) &&
            Owner.CombatState?.IsLiveCombat() == true)
        {
            int? completion = MelodyCmd.AllMelodiesCompletion(cardPlay);
            if (completion.HasValue && _paidCompletions.Add(completion.Value))
            {
                await CreatureCmd.GainBlock(Owner.CombatState!, Owner, Amount, ValueProp.Unpowered, null, null);
            }
        }
    }

    protected override void DeepCloneFields()
    {
        base.DeepCloneFields();
        _paidCompletions = new HashSet<int>(_paidCompletions);
    }

    internal override void RestoreCombatCloneReferencesFrom(
        PowerModel source,
        IReadOnlyDictionary<CardModel, CardModel> cardMap,
        IReadOnlyDictionary<Creature, Creature> creatureMap)
    {
        base.RestoreCombatCloneReferencesFrom(source, cardMap, creatureMap);
        _paidCompletions = new HashSet<int>(((LullabyPower)source)._paidCompletions);
    }

    internal override void AppendCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context)
    {
        builder.Append(_paidCompletions.Count);
        if (_paidCompletions.Count > 0)
        {
            int[] sorted = _paidCompletions.ToArray();
            Array.Sort(sorted);
            for (int i = 0; i < sorted.Length; i++)
            {
                builder.Append(sorted[i]);
            }
        }
    }
}

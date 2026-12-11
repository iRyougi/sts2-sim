using Sts2Sim.Core.Combat.StateDescription;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Commands.Builders;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.FoolArrows;
using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Entities.Powers;
using Sts2Sim.Core.Models.Cards;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>下一次由牌发起的射箭攻击击杀敌人时提升绑定 ShowOff 实例的 Aim 并自我移除；未击杀则在攻击或该牌结束后移除（v0.115.0 原版 <c>ShowOffPower</c>）。</summary>
public sealed class ShowOffPower : PowerModel
{
    private ShowOff? _showOffInstance;
    private CardModel? _shotSource;
    private AttackCommand? _shotCommand;

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;

    public ShowOff? ShowOffInstance
    {
        get => _showOffInstance;
        set
        {
            AssertMutable();
            _showOffInstance = value;
        }
    }

    public override Task AfterArrowShot(Player owner, ArrowSlot? arrow, CardModel? source)
    {
        if (!ReferenceEquals(owner.Creature, Owner) || arrow is null || source is null)
            return Task.CompletedTask;
        if (_shotSource is not null)
            return Task.CompletedTask;

        _shotSource = source;
        return Task.CompletedTask;
    }

    public override Task BeforeAttack(AttackCommand command)
    {
        if (!ReferenceEquals(command.Attacker, Owner))
            return Task.CompletedTask;
        if (_shotSource is null || _shotCommand is not null)
            return Task.CompletedTask;
        if (!ReferenceEquals(command.ModelSource, _shotSource))
            return Task.CompletedTask;

        _shotCommand = command;
        return Task.CompletedTask;
    }

    public override async Task AfterDeath(Creature target, CardModel? source, bool wasRemovalPrevented)
    {
        if (_shotCommand is not null &&
            ReferenceEquals(source, _shotSource) &&
            target.Side != Owner.Side &&
            !wasRemovalPrevented &&
            CountsAsKill(target))
        {
            _shotSource = null;
            _shotCommand = null;
            _showOffInstance?.IncreaseAim(Amount);
            await PowerCmd.Remove(this);
        }
    }

    public override async Task AfterAttack(AttackCommand command)
    {
        if (ReferenceEquals(command, _shotCommand))
        {
            _shotSource = null;
            _shotCommand = null;
            await PowerCmd.Remove(this);
        }
    }

    public override async Task AfterCardPlayed(CardPlay cardPlay)
    {
        if (_shotSource is not null && ReferenceEquals(cardPlay.Card, _shotSource))
        {
            _shotSource = null;
            _shotCommand = null;
            await PowerCmd.Remove(this);
        }
    }

    private static bool CountsAsKill(Creature target)
    {
        if (target.HasPower<IllusionPower>())
            return false;
        return target.Powers.All(p => p is MinionPower || p.ShouldOwnerDeathTriggerFatal());
    }

    protected override void DeepCloneFields()
    {
        base.DeepCloneFields();
        _shotSource = null;
        _shotCommand = null;
    }

    internal override void RestoreCombatCloneReferencesFrom(
        PowerModel source,
        IReadOnlyDictionary<CardModel, CardModel> cardMap,
        IReadOnlyDictionary<Creature, Creature> creatureMap)
    {
        base.RestoreCombatCloneReferencesFrom(source, cardMap, creatureMap);
        ShowOff? sourceCard = ((ShowOffPower)source)._showOffInstance;
        _showOffInstance = sourceCard is not null && cardMap.TryGetValue(sourceCard, out CardModel? mapped)
            ? (ShowOff)mapped
            : null;
        _shotSource = null;
        _shotCommand = null;
    }

    internal override void AppendCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context)
    {
        context.AppendCardReferences(ref builder, [_showOffInstance]);
        context.AssertTransientEmpty(
            _shotSource is null && _shotCommand is null,
            $"{nameof(_shotSource)}/{nameof(_shotCommand)}");
    }
}

using Sts2Sim.Core.Combat.StateDescription;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Commands.Builders;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Powers;
using Sts2Sim.Core.ValueProps;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>使携带者受到来自箭矢的强化攻击伤害提高指定百分比，在下次针对携带者的单体强化箭矢攻击后移除（v0.115.0 原版 <c>DislikeYouPower</c>）。</summary>
public sealed class DislikeYouPower : PowerModel
{
    private AttackCommand? _commandToModify;

    public override PowerType Type => PowerType.Debuff;
    public override PowerStackType StackType => PowerStackType.Counter;

    public override Task BeforeAttack(AttackCommand command)
    {
        if (!command.DamageProps.IsPoweredAttack())
            return Task.CompletedTask;
        if (!command.DamageProps.HasFlag(ValueProp.FromArrow))
            return Task.CompletedTask;
        if (command.SingleTarget != Owner)
            return Task.CompletedTask;
        if (_commandToModify is not null)
            return Task.CompletedTask;
        if (command.ModelSource is not null && command.ModelSource is not CardModel)
            return Task.CompletedTask;
        if (!command.DamageProps.IsPoweredAttack())
            return Task.CompletedTask;

        _commandToModify = command;
        return Task.CompletedTask;
    }

    public override decimal ModifyDamageMultiplicative(
        Creature? target,
        decimal amount,
        ValueProp props,
        Creature? dealer,
        CardModel? cardSource,
        CardPlay? cardPlay)
    {
        if (target != Owner || !props.IsPoweredAttack() || !props.HasFlag(ValueProp.FromArrow))
            return 1m;
        return 1m + (decimal)Amount / 100m;
    }

    public override async Task AfterAttack(AttackCommand command)
    {
        if (ReferenceEquals(command, _commandToModify))
        {
            _commandToModify = null;
            await PowerCmd.Remove(this);
        }
    }

    protected override void DeepCloneFields()
    {
        base.DeepCloneFields();
        _commandToModify = null;
    }

    internal override void AppendCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context)
    {
        context.AssertTransientEmpty(_commandToModify is null, nameof(_commandToModify));
    }
}

using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.FoolArrows;
using Sts2Sim.Core.Entities.Powers;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>每次拔除己方箭矢时获得能量（v0.115.0 原版 <c>YahPower</c>）。</summary>
public sealed class YahPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    public override async Task AfterArrowDislodged(ImpaledPower power, ArrowSlot arrow, CardModel? source)
    {
        if (ReferenceEquals(arrow.Owner.Creature, Owner))
        {
            await PlayerCmd.GainEnergy(Amount, Owner.Player!);
        }
    }
}

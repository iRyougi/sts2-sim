using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Powers;

namespace Sts2Sim.Core.Models.Powers;

/// <summary>每次首次获得某旋律时从抽牌堆顶自动打出对应层数张牌（v0.115.0 原版 <c>LostLutePower</c>）。</summary>
public sealed class LostLutePower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    public override async Task AfterCardPlayed(CardPlay cardPlay)
    {
        if (!ReferenceEquals(cardPlay.Card.Owner, Owner.Player))
            return;

        int triggers = 0;
        if (cardPlay.Card.Tags.Contains(CardTag.Wah) && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Wah))
            triggers++;
        if (cardPlay.Card.Tags.Contains(CardTag.Cho) && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Cho))
            triggers++;
        if (cardPlay.Card.Tags.Contains(CardTag.Ki) && MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Ki))
            triggers++;

        if (triggers > 0)
        {
            await AutoPlayCmd.FromTopOfDrawPile(Owner.CombatState!, Owner.Player!, triggers * Amount, forceExhaust: false);
        }
    }
}

using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Entities.Relics;
using Sts2Sim.Core.Rewards;
using Sts2Sim.Core.Rooms;
using Sts2Sim.Core.Runs;

namespace Sts2Sim.Core.Models.Relics;

/// <summary>Grants 15 extra gold after combat victories.</summary>
public sealed class AmethystAubergine : RelicModel
{
    private const int GoldGranted = 15;

    public override RelicRarity Rarity => RelicRarity.Common;

    public override bool IsAllowedInShops => false;

    public override void ModifyRewards(Player player, List<Reward> rewards, RoomType roomType)
    {
        if (player != Owner || !roomType.IsCombatRoom())
        {
            return;
        }

        // MegaCrit.Sts2.Core.Models.Relics.AmethystAubergine.TryModifyRewards: no gold for the final-act boss.
        if (roomType == RoomType.Boss &&
            player.RunState is RunState runState &&
            runState.CurrentActIndex >= runState.Acts.Count - 1)
        {
            return;
        }

        var gold = new GoldReward(GoldGranted, player);
        rewards.Add(gold);
    }
}

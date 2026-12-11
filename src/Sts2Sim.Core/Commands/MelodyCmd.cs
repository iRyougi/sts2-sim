using System.Numerics;
using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Players;

namespace Sts2Sim.Core.Commands;

/// <summary>Fool 旋律状态查询与清空命令（逐字移植 v0.115.0 <c>MegaCrit.Sts2.Core.Commands.MelodyCmd</c>）。
/// 偏离 #106/#965：无通用 <c>CombatHistory</c> 时由 <see cref="CombatSemanticHistory"/> 维护本回合
/// <c>CardPlayStarted</c> 与 <c>MelodiesLost</c> 时间线，行为与原版 <c>Walk</c> 逐项等价。</summary>
public static class MelodyCmd
{
    public static bool HasWahMelody(Player player) => HasMelody(player, CardTag.Wah);

    public static bool HasChoMelody(Player player) => HasMelody(player, CardTag.Cho);

    public static bool HasKiMelody(Player player) => HasMelody(player, CardTag.Ki);

    public static bool HasMelody(Player player, CardTag cardTag)
    {
        byte bit = MelodyBitOrThrow(cardTag);
        return (Walk(player, stopAt: null).HeldMask & bit) != 0;
    }

    /// <summary>此次出牌是否为当前旋律段（自本回合开始或最近一次 <see cref="LoseAll"/> 以来）首次打出该旋律标签。
    /// 逐字对应 v0.115.0 原版 <c>MelodyCmd.IsFirstPlayOfMelody</c>。</summary>
    public static bool IsFirstPlayOfMelody(CardPlay cardPlay, CardTag cardTag)
    {
        byte bit = MelodyBitOrThrow(cardTag);
        CombatSemanticHistory.MelodyWalkResult walk = Walk(cardPlay.Player, stopAt: cardPlay);
        return walk.ReachedPlay && cardPlay.Card.Tags.Contains(cardTag) && (walk.HeldMask & bit) == 0;
    }

    public static int MelodyCount(Player player) =>
        BitOperations.PopCount(Walk(player, stopAt: null).HeldMask);

    /// <summary>返回此次出牌开始时（计入其自身标签）所处的三旋律集齐序号，未集齐则返回 <c>null</c>。
    /// 逐字对应 v0.115.0 原版 <c>MelodyCmd.AllMelodiesCompletion(CardPlay)</c>。</summary>
    public static int? AllMelodiesCompletion(CardPlay cardPlay)
    {
        CombatSemanticHistory.MelodyWalkResult walk = Walk(cardPlay.Player, stopAt: cardPlay);
        byte mask = walk.ReachedPlay
            ? (byte)(walk.HeldMask | CombatSemanticHistory.MelodyMaskOf(cardPlay.Card))
            : walk.HeldMask;
        return mask == CombatSemanticHistory.AllMelodiesMask ? walk.Resets : null;
    }

    /// <summary>返回玩家当前所持三旋律的集齐序号，未集齐则返回 <c>null</c>。
    /// 逐字对应 v0.115.0 原版 <c>MelodyCmd.AllMelodiesCompletion(Player)</c>。</summary>
    public static int? AllMelodiesCompletion(Player player)
    {
        CombatSemanticHistory.MelodyWalkResult walk = Walk(player, stopAt: null);
        return walk.HeldMask == CombatSemanticHistory.AllMelodiesMask ? walk.Resets : null;
    }

    /// <summary>清空玩家当前所持全部旋律（写入 <c>MelodiesLostEntry</c> 重置点）。</summary>
    public static void LoseAll(Player player)
    {
        if (player.Creature.CombatState is CombatState state && state.IsLiveCombat())
        {
            state.SemanticHistory.RecordMelodiesLost(state, player);
        }
    }

    private static CombatSemanticHistory.MelodyWalkResult Walk(Player player, CardPlay? stopAt)
    {
        if (player.Creature.CombatState is not CombatState state)
        {
            return default;
        }

        return state.SemanticHistory.WalkMelodyThisTurn(state, player, stopAt);
    }

    private static byte MelodyBitOrThrow(CardTag cardTag) => cardTag switch
    {
        CardTag.Wah => CombatSemanticHistory.WahBit,
        CardTag.Cho => CombatSemanticHistory.ChoBit,
        CardTag.Ki => CombatSemanticHistory.KiBit,
        _ => throw new InvalidOperationException($"{cardTag} is not a valid song tag"),
    };
}

namespace Sts2Sim.Core.Entities.Creatures;

/// <summary>
/// 伤害预览时点。逐字移植自 v0.115.0（<c>MegaCrit.Sts2.Core.Entities.Creatures.DamagePreviewTiming</c>）。
/// </summary>
public enum DamagePreviewTiming
{
    /// <summary>非预览，当前立即结算的真实伤害。</summary>
    None,

    /// <summary>预览立即造成的伤害（如卡面动态伤害变量）。</summary>
    Immediate,

    /// <summary>预览中毒伤害（敌方回合开始后触发）。</summary>
    Poison,
}

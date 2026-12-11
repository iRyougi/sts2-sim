using System.Reflection;
using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Hooks;
using Sts2Sim.Core.Models.Afflictions;
using Sts2Sim.Core.Combat.StateDescription;

namespace Sts2Sim.Core.Models;

/// <summary>
/// 卡牌基类。偏离 #32：无完整 <c>CardEnergyCost</c> 修饰符叠加链（Replay 部分已由
/// <see cref="BaseReplayCount"/> 实现，见偏离 #105）；Plan06c Task 8 仅补齐精确的
/// <see cref="TemporaryFreeThisTurn"/> 窄化能力。<see cref="EnergyCost"/> 是解析好的费用；
/// X 费由资源快照结算。偏离 #33：HasUnplayableKeyword 已在 Plan06e 落地，
/// BlockedByCardLogic 的正式门禁在 Plan08b-3d 补齐。
/// </summary>
public abstract class CardModel : AbstractModel, ICombatStateDescriptionContributor
{
    public abstract CardType Type { get; }

    public abstract CardRarity Rarity { get; }

    public abstract TargetType TargetType { get; }

    public virtual bool IsColorless => false;

    /// <summary>Whether the real card has <c>MultiplayerConstraint.MultiplayerOnly</c>.</summary>
    public virtual bool IsMultiplayerOnly => false;

    /// <summary>Whether this card can be generated or offered in Blitz mode.</summary>
    public virtual bool IsAllowedInBlitz => true;

    /// <summary>Whether this card is eligible for random generation by modifiers and rewards.</summary>
    public virtual bool CanBeGeneratedByModifiers => true;

    /// <summary>Whether this card is eligible for generated-card effects.</summary>
    public virtual bool CanBeGeneratedInCombat => true;

    /// <summary>Whether the card's own rules can grant Block.</summary>
    public virtual bool GainsBlock => false;

    protected abstract int CanonicalEnergyCost { get; }

    /// <summary>The unmodified source cost used by effects that must ignore temporary combat costs.</summary>
    public int CanonicalEnergyCostValue => CanonicalEnergyCost;

    protected virtual int CanonicalStarCost => -1;

    protected virtual bool IsPlayable => true;

    /// <summary>逐字移植 <c>CardModel.ShouldGlowGold</c>（v0.113.1）：牌自身条件，否则看附魔。手牌里实际显示还要满足
    /// <c>NHandCardHolder</c> 的门（可打出且处于出牌阶段），见 <c>VisibleContentProjection.ForCard</c>。</summary>
    public bool ShouldGlowGold => ShouldGlowGoldInternal || (_enchantments is { } list && HasGoldGlow(list));

    /// <summary>逐字移植 <c>CardModel.ShouldGlowRed</c>（v0.113.1）。</summary>
    public bool ShouldGlowRed => ShouldGlowRedInternal || (_enchantments is { } list && HasRedGlow(list));

    private static bool HasGoldGlow(List<EnchantmentModel> enchantments)
    {
        for (int i = 0; i < enchantments.Count; i++)
        {
            if (enchantments[i].ShouldGlowGold) return true;
        }
        return false;
    }

    private static bool HasRedGlow(List<EnchantmentModel> enchantments)
    {
        for (int i = 0; i < enchantments.Count; i++)
        {
            if (enchantments[i].ShouldGlowRed) return true;
        }
        return false;
    }

    /// <summary>逐字移植 <c>CardModel.ShouldGlowGoldInternal</c>：子类覆写，只许读玩家可见的状态。</summary>
    protected virtual bool ShouldGlowGoldInternal => false;

    /// <summary>逐字移植 <c>CardModel.ShouldGlowRedInternal</c>。</summary>
    protected virtual bool ShouldGlowRedInternal => false;

    protected virtual bool IsXEnergyCost => false;

    protected virtual bool IsXStarCost => false;

    private int _energyCostUpgradeDelta;
    private int _energyCostThisCombatDelta;
    private int _energyCostThisTurnDelta;
    private List<LocalEnergyModifier>? _localEnergyModifiers;

    /// <summary>原版 <c>CardEnergyCost.CapturedXValue</c>：X 费卡在 <c>SpendEnergy</c> 或
    /// <c>CardCmd.AutoPlay(skipXCapture: false)</c> 时写入，之后不清零，克隆时随实例复制。
    /// v0.113.1 的 <c>CompareTo</c> 通过 <c>EnergyCost.GetResolved()</c> 读取它。</summary>
    private int _capturedEnergyXValue;

    private enum LocalEnergyModifierKind
    {
        FreeThisTurn,
        FreeUntilPlayed,
        FreeThisCombat,
        SetThisTurn,
        SetThisTurnOrUntilPlayed,
        SetThisCombat,
        AddThisCombat,
        AddThisTurn,
        AddUntilPlayed,
        AddThisTurnOrUntilPlayed,
    }

    /// <summary><paramref name="ReduceOnly"/> 对应原版 <c>LocalCostModifier.IsReduceOnly</c>：绝对修饰只在
    /// 能降低当前费用时生效（<c>Math.Min(当前费用, Amount)</c>）。</summary>
    private readonly record struct LocalEnergyModifier(
        LocalEnergyModifierKind Kind, int Amount, bool ReduceOnly = false)
    {
        public bool IsAbsolute => Kind is
            LocalEnergyModifierKind.FreeThisTurn or
            LocalEnergyModifierKind.FreeUntilPlayed or
            LocalEnergyModifierKind.FreeThisCombat or
            LocalEnergyModifierKind.SetThisTurn or
            LocalEnergyModifierKind.SetThisTurnOrUntilPlayed or
            LocalEnergyModifierKind.SetThisCombat;

        public bool ClearsAfterPlay => Kind is
            LocalEnergyModifierKind.FreeUntilPlayed or
            LocalEnergyModifierKind.SetThisTurnOrUntilPlayed or
            LocalEnergyModifierKind.AddUntilPlayed or
            LocalEnergyModifierKind.AddThisTurnOrUntilPlayed;

    }

    public virtual int EnergyCost => ResolveEnergyCost(out _);

    /// <summary>Energy cost after ordered card-local changes, before combat-wide cost hooks.</summary>
    public int LocalEnergyCost => ResolveLocalEnergyCost();

    /// <summary>Upgraded base costs, excluding card-local changes and combat-wide hooks.</summary>
    internal bool HasPositiveBaseEnergyOrStarCost =>
        (!IsXEnergyCost && CanonicalEnergyCost - _energyCostUpgradeDelta > 0) || CanonicalStarCost > 0;

    private int ResolveEnergyCost(out bool hookModified)
    {
        hookModified = false;
        int resolvedCost = ResolveLocalEnergyCost();
        if (IsXEnergyCost)
            return resolvedCost;

        if (CombatState is not ICombatState combatState)
        {
            return resolvedCost;
        }

        decimal modified = Hook.ModifyEnergyCostInCombat(
            combatState, this, resolvedCost, out hookModified);
        return hookModified ? (int)Math.Max(0m, modified) : resolvedCost;
    }

    private int ResolveLocalEnergyCost()
    {
        if (CanonicalEnergyCost < 0)
            return CanonicalEnergyCost;
        // Native CardEnergyCost.GetWithModifiers returns the base cost for CostsX.
        if (IsXEnergyCost)
            return CanonicalEnergyCost;
        int cost = Math.Max(0, CanonicalEnergyCost - _energyCostUpgradeDelta);
        if (_localEnergyModifiers is { } modifiers)
        {
            for (int i = 0; i < modifiers.Count; i++)
            {
                LocalEnergyModifier modifier = modifiers[i];
                cost = modifier.IsAbsolute
                    ? (modifier.ReduceOnly ? Math.Min(cost, modifier.Amount) : modifier.Amount)
                    : cost + modifier.Amount;
            }
        }
        return Math.Max(0, cost);
    }

    private void AddLocalEnergyModifier(LocalEnergyModifier modifier)
    {
        (_localEnergyModifiers ??= new List<LocalEnergyModifier>(2)).Add(modifier);
    }

    private void RemoveLocalEnergyModifiers(Predicate<LocalEnergyModifier> match)
    {
        if (_localEnergyModifiers is null)
        {
            return;
        }

        _localEnergyModifiers.RemoveAll(match);
        if (_localEnergyModifiers.Count == 0)
        {
            _localEnergyModifiers = null;
        }
    }

    public virtual int StarCost => ResolveStarCost();

    /// <summary>Card-local star cost before combat-wide hooks are applied.</summary>
    public int LocalStarCost => TemporaryStarCostOverrideThisTurn ??
        (TemporaryFreeThisTurn || TemporaryFreeUntilPlayed || TemporaryFreeThisCombat
            ? 0 : CanonicalStarCost);

    private int ResolveStarCost()
    {
        // Native GetStarCostWithModifiers returns current stars for X before consulting
        // temporary star costs or combat-wide cost hooks.
        if (IsXStarCost)
            return Owner?.PlayerCombatState?.Stars ?? 0;

        int resolvedCost = LocalStarCost;
        if (CombatState is not ICombatState combatState)
        {
            return resolvedCost;
        }

        decimal modified = Hook.ModifyStarCostInCombat(
            combatState, this, resolvedCost, out bool hookModified);
        return hookModified ? (int)Math.Max(0m, modified) : resolvedCost;
    }

    public bool HasStarCost => CanonicalStarCost >= 0 || IsXStarCost;

    /// <summary>供 Jackpot 等"只生成0费卡"效果判断——真实游戏读 <c>CardEnergyCost.CostsX</c>，
    /// 本项目没有那层修饰符对象，直接暴露 <see cref="IsXEnergyCost"/>。</summary>
    public bool CostsXEnergy => IsXEnergyCost;

    public bool CostsXStar => IsXStarCost;

    /// <summary>A transient copy created for effects that replay a card without retaining it.</summary>
    public bool IsDupe { get; private set; }

    private bool _exhaustOnNextPlay;

    /// <summary>For draw-pile auto-play effects such as Havoc. The command sets this before
    /// attempting the play; normal result-pile resolution consumes it.</summary>
    public bool ExhaustOnNextPlay
    {
        get => _exhaustOnNextPlay;
        internal set { AssertMutable(); _exhaustOnNextPlay = value; }
    }

    public int CurrentUpgradeLevel { get; private set; }

    /// <summary>v0.113.1 原版 <c>CardModel.CompareTo</c> 的完整次序：Id → <see cref="CurrentUpgradeLevel"/> →
    /// 附魔 Id → 苦难 Id（均为可空 <c>ModelId.Compare</c>，null 在前）→ <c>EnergyCost.GetResolved()</c> →
    /// <see cref="BaseReplayCount"/> → 按 Ordinal 排序的 DynamicVar 键逐个比较 BaseValue。
    /// 洗牌前的 <c>StableShuffle</c> 用不稳定的 <c>List.Sort</c> 依赖这个顺序；同 Id、同升级的实例
    /// 只有在这些实例状态上不同时才分出先后。DynamicVar 一步只比较运行时会改写的键，其余键在同 Id、
    /// 同升级时恒等（见 <see cref="Cards.CardComparisonBaseValues"/>）。</summary>
    public override int CompareTo(AbstractModel? other)
    {
        if (ReferenceEquals(this, other))
        {
            return 0;
        }

        if (other is null)
        {
            return 1;
        }

        int byId = base.CompareTo(other);
        if (byId != 0)
        {
            return byId;
        }

        CardModel card = (CardModel)other;
        int byUpgrade = CurrentUpgradeLevel.CompareTo(card.CurrentUpgradeLevel);
        if (byUpgrade != 0)
        {
            return byUpgrade;
        }

        int byEnchantment = ModelId.Compare(EnchantmentIdForComparison, card.EnchantmentIdForComparison);
        if (byEnchantment != 0)
        {
            return byEnchantment;
        }

        int byAffliction = ModelId.Compare(_affliction?.Id, card._affliction?.Id);
        if (byAffliction != 0)
        {
            return byAffliction;
        }

        int byCost = ResolvedEnergyCostForComparison.CompareTo(card.ResolvedEnergyCostForComparison);
        if (byCost != 0)
        {
            return byCost;
        }

        int byReplay = BaseReplayCount.CompareTo(card.BaseReplayCount);
        if (byReplay != 0)
        {
            return byReplay;
        }

        return Cards.CardComparisonBaseValues.Compare(this, card);
    }

    /// <summary>原版单附魔槽 <c>Enchantment?.Id</c>；模拟器的列表最多一项（<see cref="AttachEnchantment"/>）。</summary>
    private ModelId? EnchantmentIdForComparison => _enchantments is { Count: > 0 } ? _enchantments[0].Id : null;

    /// <summary>原版 <c>CardEnergyCost.GetResolved()</c>：X 费返回捕获值；否则
    /// <c>Math.Max(0, GetWithModifiers(All))</c>，其中不可打出（基础费 &lt; 0）的卡不经修饰直接得 0。</summary>
    internal int ResolvedEnergyCostForComparison =>
        IsXEnergyCost ? _capturedEnergyXValue
        : CanonicalEnergyCost < 0 ? 0
        : Math.Max(0, EnergyCost);

    /// <summary>原版 <c>CardEnergyCost.CapturedXValue</c> 当前值（仅 X 费卡有意义）。</summary>
    internal int CapturedEnergyXValue => _capturedEnergyXValue;

    private void CaptureEnergyXValue(int amount)
    {
        if (IsXEnergyCost)
        {
            _capturedEnergyXValue = amount;
        }
    }

    public virtual int MaxUpgradeLevel => 1;

    public bool IsUpgraded => CurrentUpgradeLevel > 0;

    public bool IsUpgradable => CurrentUpgradeLevel < MaxUpgradeLevel;

    /// <summary>偏离 #105（部分解决 #32）：额外重复出牌次数,逐字移植 <c>CardModel.BaseReplayCount</c>；
    /// 偏离 #146 的附魔窄切片先折叠 <c>Enchantment.EnchantPlayCount</c>，再交给全局
    /// <c>Hook.ModifyCardPlayCount</c>；
    /// <see cref="PlayAsync"/> 直接把这个值当最终重复次数用。</summary>
    public int BaseReplayCount { get; set; }

    /// <summary>本回合剩余时间内把能量费用覆写为0；星愿费用不受影响。</summary>
    public bool TemporaryFreeThisTurn { get; private set; }

    /// <summary>Retain this card only through the current player turn's hand flush.</summary>
    public bool TemporaryRetainThisTurn { get; private set; }

    /// <summary>Sly applies only through the current player's turn.</summary>
    public bool TemporarySlyThisTurn { get; private set; }

    internal void ApplyTemporaryRetainThisTurn()
    {
        AssertMutable();
        TemporaryRetainThisTurn = true;
    }

    internal void ClearTemporaryRetainThisTurn()
    {
        AssertMutable();
        TemporaryRetainThisTurn = false;
    }

    internal void ApplyTemporarySlyThisTurn()
    {
        AssertMutable();
        TemporarySlyThisTurn = true;
    }

    internal void ClearTemporarySlyThisTurn()
    {
        AssertMutable();
        TemporarySlyThisTurn = false;
    }

    /// <summary>原版 <c>CardEnergyCost.Set*</c> 的守卫 <c>if (cost != 0 || Canonical >= 0)</c> 取反：对基础费用为 -1 的
    /// 不可打出牌（诅咒）"设为 0"时不记录修饰。X 费的 Canonical 为 0，不受影响。</summary>
    private bool IgnoresZeroEnergyCostModifier(int cost) =>
        cost == 0 && !IsXEnergyCost && CanonicalEnergyCost < 0;

    /// <summary>"免费"标志同时驱动星费（<see cref="LocalStarCost"/>），而原版星费没有上述守卫：
    /// 能量部分被守卫挡下时，仍需在牌带星费时置标志。</summary>
    private bool FreeFlagStillNeededForStars => CanonicalStarCost > 0;

    public void MakeTemporaryFreeThisTurn()
    {
        AssertMutable();
        bool energyIgnored = IgnoresZeroEnergyCostModifier(0);
        if (!energyIgnored || FreeFlagStillNeededForStars)
        {
            TemporaryFreeThisTurn = true;
        }
        if (!energyIgnored)
        {
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.FreeThisTurn, 0));
        }
    }

    internal void ClearTemporaryFreeThisTurn()
    {
        AssertMutable();
        TemporaryFreeThisTurn = false;
        RemoveLocalEnergyModifiers(static modifier => modifier.Kind == LocalEnergyModifierKind.FreeThisTurn);
    }

    /// <summary>Remains free across turn boundaries until the card is actually played.</summary>
    // 偏离 #139：依照 Plan06d 的 MakeFreeUntilPlayed 设计，首次打出后清除；真实 SetToFreeThisCombat 会持续整场战斗。
    public bool TemporaryFreeUntilPlayed { get; private set; }

    public void MakeFreeUntilPlayed()
    {
        AssertMutable();
        bool energyIgnored = IgnoresZeroEnergyCostModifier(0);
        if (!energyIgnored || FreeFlagStillNeededForStars)
        {
            TemporaryFreeUntilPlayed = true;
        }
        if (!energyIgnored)
        {
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.FreeUntilPlayed, 0));
        }
    }

    /// <summary>Remains free for both energy and star costs through this combat.</summary>
    public bool TemporaryFreeThisCombat { get; private set; }

    public void MakeFreeThisCombat()
    {
        AssertMutable();
        bool energyIgnored = IgnoresZeroEnergyCostModifier(0);
        if (!energyIgnored || FreeFlagStillNeededForStars)
        {
            TemporaryFreeThisCombat = true;
        }
        if (!energyIgnored)
        {
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.FreeThisCombat, 0));
        }
    }

    /// <summary>A fixed energy-cost override for the current turn, with precedence over free flags.</summary>
    public int? TemporaryCostOverrideThisTurn { get; private set; }

    public void SetTemporaryCostOverrideThisTurn(int cost)
    {
        AssertMutable();
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        if (IgnoresZeroEnergyCostModifier(cost))
        {
            return;
        }
        TemporaryCostOverrideThisTurn = cost;
        AddLocalEnergyModifier(new(LocalEnergyModifierKind.SetThisTurn, cost));
    }

    internal void ClearTemporaryCostOverrideThisTurn()
    {
        AssertMutable();
        TemporaryCostOverrideThisTurn = null;
        RemoveLocalEnergyModifiers(static modifier => modifier.Kind == LocalEnergyModifierKind.SetThisTurn);
    }

    /// <summary>A fixed energy-cost override until the turn ends or this card is first played.</summary>
    public int? TemporaryCostOverrideThisTurnOrUntilPlayed { get; private set; }

    /// <summary>The star-cost part of SetToFreeThisTurn, cleared after play or at turn end.</summary>
    public int? TemporaryStarCostOverrideThisTurn { get; private set; }

    public void SetToFreeThisTurn()
    {
        AssertMutable();
        // Upstream local cost modifiers do not replace either kind of X cost.
        if (!CostsXEnergy)
        {
            SetTemporaryCostOverrideThisTurnOrUntilPlayed(0);
        }
        if (!CostsXStar)
        {
            TemporaryStarCostOverrideThisTurn = 0;
        }
    }

    internal void ClearTemporaryStarCostOverrideThisTurn()
    {
        AssertMutable();
        TemporaryStarCostOverrideThisTurn = null;
    }

    /// <param name="reduceOnly">原版 <c>reduceOnly</c>（"降低"类效果，如 Enlightenment）：只在能降低当前费用时生效，
    /// 之前的更低修饰过期后它才真正起作用。</param>
    public void SetTemporaryCostOverrideThisTurnOrUntilPlayed(int cost, bool reduceOnly = false)
    {
        AssertMutable();
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        if (IgnoresZeroEnergyCostModifier(cost))
        {
            return;
        }
        TemporaryCostOverrideThisTurnOrUntilPlayed = cost;
        AddLocalEnergyModifier(new(LocalEnergyModifierKind.SetThisTurnOrUntilPlayed, cost, reduceOnly));
    }

    internal void ClearTemporaryCostOverrideThisTurnOrUntilPlayed()
    {
        AssertMutable();
        TemporaryCostOverrideThisTurnOrUntilPlayed = null;
        RemoveLocalEnergyModifiers(static modifier => modifier.Kind is
            LocalEnergyModifierKind.SetThisTurnOrUntilPlayed or
            LocalEnergyModifierKind.AddThisTurnOrUntilPlayed);
    }

    private CardModel? _deckVersion;
    private CardModel? _cloneOf;

    /// <summary>The source of a combat-created clone; distinct from persistent-deck identity.</summary>
    public CardModel? CloneOf => _cloneOf;

    /// <summary>The persistent deck card represented by this combat copy, if any.</summary>
    public CardModel? DeckVersion => _deckVersion;

    internal void AssignDeckVersionInternal(CardModel? deckVersion)
    {
        AssertMutable();
        _deckVersion = deckVersion;
    }

    public int? TemporaryCostOverrideThisCombat { get; private set; }

    /// <param name="reduceOnly">见 <see cref="SetTemporaryCostOverrideThisTurnOrUntilPlayed"/>。</param>
    public void SetTemporaryCostOverrideThisCombat(int cost, bool reduceOnly = false)
    {
        AssertMutable();
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        if (IgnoresZeroEnergyCostModifier(cost))
        {
            return;
        }
        TemporaryCostOverrideThisCombat = cost;
        AddLocalEnergyModifier(new(LocalEnergyModifierKind.SetThisCombat, cost, reduceOnly));
    }

    /// <summary>Adds a local modifier after the currently resolved local cost for this combat.</summary>
    public void AddEnergyCostThisCombat(int amount)
    {
        AssertMutable();
        _energyCostThisCombatDelta = checked(_energyCostThisCombatDelta + amount);
        if (amount != 0)
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.AddThisCombat, amount));
    }

    /// <summary>Adds a relative local energy modifier lasting until the turn ends (including replays).</summary>
    public void AddEnergyCostThisTurn(int amount)
    {
        AssertMutable();
        _energyCostThisTurnDelta = checked(_energyCostThisTurnDelta + amount);
        if (amount != 0)
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.AddThisTurn, amount));
    }

    /// <summary>Adds a relative local cost modifier that survives turns until the first play.</summary>
    public void AddEnergyCostUntilPlayed(int amount)
    {
        AssertMutable();
        if (amount != 0)
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.AddUntilPlayed, amount));
    }

    /// <summary>Adds a relative local cost modifier that clears after first play or turn end.</summary>
    public void AddEnergyCostThisTurnOrUntilPlayed(int amount)
    {
        AssertMutable();
        if (amount != 0)
            AddLocalEnergyModifier(new(LocalEnergyModifierKind.AddThisTurnOrUntilPlayed, amount));
    }

    internal void ClearEnergyCostThisTurn()
    {
        AssertMutable();
        _energyCostThisTurnDelta = 0;
        RemoveLocalEnergyModifiers(static modifier => modifier.Kind == LocalEnergyModifierKind.AddThisTurn);
    }

    /// <summary>
    /// The source enum also contains Sly; Eternal is modeled for persistent-deck cards.
    /// </summary>
    protected virtual IReadOnlyCollection<CardKeyword> CanonicalKeywords => Array.Empty<CardKeyword>();

    protected virtual IReadOnlyCollection<CardTag> CanonicalTags => Array.Empty<CardTag>();

    private HashSet<CardKeyword>? _keywordOverride;

    /// <summary>原版 v0.113.1 <c>_keywordsAddedFromOutside/_keywordsRemovedFromOutside</c>：非升级来源的关键字增删，
    /// 降级时在 canonical 关键字上重放（#922）。</summary>
    private HashSet<CardKeyword>? _keywordsAddedFromOutside;

    private HashSet<CardKeyword>? _keywordsRemovedFromOutside;

    /// <summary>原版 <c>_isUpgrading</c>：OnUpgrade 期间为真，升级自身的关键字改动不记为外部来源。</summary>
    private bool _isUpgrading;

    private List<EnchantmentModel>? _enchantments;

    private AfflictionModel? _affliction;

    [ThreadStatic]
    private static HashSet<CardKeyword>? _globalKeywordScratch;

    /// <summary>卡牌自身的关键字，不含战斗中其他模型给的全局关键字（如 HexPower 给 Hexed 卡的虚无）。对应原版
    /// <c>GetKeywordsWithSources(KeywordSources.Local)</c>；增删关键字都以它为基准，避免把全局关键字固化进卡牌。</summary>
    internal IReadOnlyCollection<CardKeyword> LocalKeywords =>
        (IReadOnlyCollection<CardKeyword>?)_keywordOverride ?? CanonicalKeywords;

    /// <summary>本地加全局关键字（原版 <c>KeywordSources.All</c>）。</summary>
    public IReadOnlyCollection<CardKeyword> Keywords => GetKeywordsWithSources(KeywordSources.All);

    /// <summary>
    /// 原版 <c>CardModel.GetKeywordsWithSources</c>：规范实例或不在战斗中时只有本地关键字；否则把本地关键字交给
    /// <see cref="Hook.ModifyKeywordsInCombat"/> 按需计算全局关键字，结果不写回卡牌。
    /// </summary>
    /// <remarks>
    /// 已构造类型仅包含原版 HexPower / PhantomBladesPower 覆写时，既无 Hexed 又非 Shiv 的卡不可能获得全局关键字，直接返回本地集合。
    /// 其它情况仍逐次派发；为了不在每次读取时新建集合，这里借用线程内的临时集合；
    /// 全局关键字没有改变结果时直接返回本地集合，有改变时才复制。监听者在修改过程中如果重入读取关键字，
    /// 会拿到新的临时集合，不会互相覆盖。
    /// </remarks>
    public IReadOnlyCollection<CardKeyword> GetKeywordsWithSources(KeywordSources sources)
    {
        IReadOnlyCollection<CardKeyword> local = sources.HasFlag(KeywordSources.Local)
            ? LocalKeywords
            : Array.Empty<CardKeyword>();
        if (!sources.HasFlag(KeywordSources.Global) || IsCanonical || CombatState is not ICombatState combatState)
        {
            return local;
        }

        if (Affliction is not Hexed && GlobalKeywordsRequireHexed && !Tags.Contains(CardTag.Shiv))
        {
            return local;
        }

        HashSet<CardKeyword> scratch = _globalKeywordScratch ?? new HashSet<CardKeyword>();
        _globalKeywordScratch = null;
        try
        {
            scratch.UnionWith(local);
            Hook.ModifyKeywordsInCombat(combatState, this, scratch);
            return scratch.SetEquals(local) ? local : new HashSet<CardKeyword>(scratch);
        }
        finally
        {
            scratch.Clear();
            _globalKeywordScratch = scratch;
        }
    }

    public bool IsRemovable => Pile?.Type != PileType.Deck || !HasKeyword(CardKeyword.Eternal);

    public bool IsTransformable => Pile?.Type != PileType.Deck || !HasKeyword(CardKeyword.Eternal);

    public IReadOnlyCollection<CardTag> Tags => CanonicalTags;

    public IReadOnlyList<EnchantmentModel> Enchantments =>
        (IReadOnlyList<EnchantmentModel>?)_enchantments ?? Array.Empty<EnchantmentModel>();

    /// <summary>The underlying enchantment list when present, for allocation- and interface-free reads in hook dispatch (Plan 09-O).</summary>
    internal List<EnchantmentModel>? EnchantmentList => _enchantments;

    public AfflictionModel? Affliction => _affliction;

    public Player Owner { get; private set; } = null!;

    internal bool HasOwner => Owner is not null;

    public CardPile? Pile { get; private set; }


    private int? _floorAddedToDeck;

    /// <summary>The run floor on which this card permanently entered its owner's deck, or null if unknown.</summary>
    public int? FloorAddedToDeck
    {
        get => _floorAddedToDeck;
        set
        {
            AssertMutable();
            _floorAddedToDeck = value;
        }
    }

    public ICombatState? CombatState => Owner?.Creature.CombatState;

    public override bool ShouldReceiveCombatHooks => true;

    /// <summary>Whether this card has an effect while retained in hand at turn end. Mirrors the real game's CardModel.HasTurnEndInHandEffect.</summary>
    protected virtual bool HasTurnEndInHandEffect => false;

    /// <summary>The turn-end effect of a card held in hand. 原版 <c>CombatManager.DoTurnEndCards</c> 先把牌移入打出区再调用，
    /// 所以结算时这张牌已不在手里；需要"结算前的手牌"的卡（Regret）在 <c>BeforeSideTurnEnd</c> 里自行记录。</summary>
    protected virtual Task OnTurnEndInHand() => Task.CompletedTask;

    protected bool IsEligibleForTurnEndInHandEffect(
        CombatSide side,
        IEnumerable<Creature> participants) =>
        HasTurnEndInHandEffect &&
        side == CombatSide.Player &&
        Pile?.Type == PileType.Hand &&
        Owner is not null &&
        participants.Contains(Owner.Creature);

    internal bool HasTurnEndInHandEffectInternal => HasTurnEndInHandEffect;

    /// <summary>Read-only turn-end hand-effect flag for branch evaluation.</summary>
    public bool HasTurnEndInHandEffectForPrediction => HasTurnEndInHandEffect;

    /// <summary>由 <see cref="Combat.CombatEngine"/> 的回合结束流程在把牌移入打出区之后调用（原版 <c>OnTurnEndInHandWrapper</c>）。</summary>
    internal Task ResolveTurnEndInHandEffect() => OnTurnEndInHand();

    public bool HasKeyword(CardKeyword keyword) =>
        (keyword == CardKeyword.Retain && TemporaryRetainThisTurn) ||
        (keyword == CardKeyword.Sly && TemporarySlyThisTurn) ||
        Keywords.Contains(keyword);

    public void Upgrade()
    {
        AssertMutable();
        if (!IsUpgradable)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} is not upgradable (level {CurrentUpgradeLevel}/{MaxUpgradeLevel}).");
        }

        CurrentUpgradeLevel++;
        // 原版 v0.113.1 UpgradeInternal：升级自身的关键字增删不记为外部来源。
        _isUpgrading = true;
        try
        {
            OnUpgrade();
        }
        finally
        {
            _isUpgrading = false;
        }
    }

    protected virtual void OnUpgrade()
    {
    }

    /// <summary>v0.114.0 原版 <c>CardModel.RemoveAllUpgradesInternal</c>：降级全部等级。
    /// 0 级牌：原版 <c>DowngradeInternal(0)</c> 只按同一规则重建 0 级关键字，结果与现状相同，这里直接返回。</summary>
    public void RemoveAllUpgrades()
    {
        AssertMutable();
        if (CurrentUpgradeLevel == 0)
        {
            return;
        }

        Downgrade(CurrentUpgradeLevel);
    }

    /// <summary>v0.114.0 原版 <c>CardModel.DowngradeInternal(int downgradeAmount = 1)</c>：先回到 0 级，
    /// 再静默升级回 <c>原等级 - downgradeAmount</c>。单级牌与旧版"回到 0 级"相同；多级牌（DingyDagger）只降指定级数。</summary>
    public void Downgrade(int downgradeAmount = 1)
    {
        AssertMutable();
        if (CurrentUpgradeLevel <= 0)
        {
            throw new InvalidOperationException("Card is not upgraded.");
        }

        if (downgradeAmount <= 0 || downgradeAmount > CurrentUpgradeLevel)
        {
            throw new ArgumentOutOfRangeException(
                nameof(downgradeAmount),
                downgradeAmount,
                $"Downgrade amount must be within 1..{CurrentUpgradeLevel}.");
        }

        int targetLevel = CurrentUpgradeLevel - downgradeAmount;
        CardModel lowerLevel = CreateCanonicalReplay(0);
        CardModel currentLevel = CreateCanonicalReplay(CurrentUpgradeLevel);
        Dictionary<FieldInfo, object> lowerNumeric = lowerLevel.CaptureUpgradeNumericState();
        Dictionary<FieldInfo, object> currentNumeric = currentLevel.CaptureUpgradeNumericState();

        // 原版 v0.113.1 DowngradeInternal：canonical 本地关键字 ∪ 外部增加 − 外部移除（#922）。
        // 数值仍用升级差值法（偏离登记 Thrash 条目），运行时增长不回退。
        var restoredKeywords = new HashSet<CardKeyword>(lowerLevel.LocalKeywords);
        if (_keywordsAddedFromOutside is not null)
        {
            restoredKeywords.UnionWith(_keywordsAddedFromOutside);
        }
        if (_keywordsRemovedFromOutside is not null)
        {
            restoredKeywords.ExceptWith(_keywordsRemovedFromOutside);
        }
        foreach ((FieldInfo field, object currentCanonicalValue) in currentNumeric)
        {
            object lowerCanonicalValue = lowerNumeric[field];
            if (Equals(currentCanonicalValue, lowerCanonicalValue))
            {
                continue;
            }

            object runtimeValue = field.GetValue(this)
                ?? throw new InvalidOperationException(
                    $"Upgrade field {field.Name} unexpectedly became null.");
            object upgradeDelta = SubtractNumeric(
                currentCanonicalValue, lowerCanonicalValue, field.FieldType);
            field.SetValue(
                this,
                SubtractNumeric(runtimeValue, upgradeDelta, field.FieldType));
        }

        CurrentUpgradeLevel = 0;
        SetEffectiveKeywords(restoredKeywords);

        // 原版重建 0 级后 UpgradeInternal(silent: true) 逐级升回目标等级（模拟器没有 Upgraded 事件，静默无差别）。
        for (int level = 0; level < targetLevel; level++)
        {
            Upgrade();
        }
    }

    private Dictionary<FieldInfo, object> CaptureUpgradeNumericState()
    {
        var result = new Dictionary<FieldInfo, object>();
        for (Type? type = GetType();
             type is not null && typeof(CardModel).IsAssignableFrom(type);
             type = type.BaseType)
        {
            foreach (FieldInfo field in type.GetFields(
                         BindingFlags.Instance | BindingFlags.Public |
                         BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                Type fieldType = field.FieldType;
                if (field.Name == "<CurrentUpgradeLevel>k__BackingField")
                {
                    continue;
                }

                if (!field.IsStatic &&
                    (fieldType == typeof(int) || fieldType == typeof(decimal)))
                {
                    result.Add(
                        field,
                        field.GetValue(this)
                            ?? throw new InvalidOperationException(
                                $"Upgrade field {field.Name} unexpectedly became null."));
                }
            }
        }

        return result;
    }

    private CardModel CreateCanonicalReplay(int upgradeLevel)
    {
        var replay = (CardModel)ModelDb.Get(GetType()).MutableClone();
        for (int level = 0; level < upgradeLevel; level++)
        {
            replay.Upgrade();
        }

        return replay;
    }

    private void SetEffectiveKeywords(IEnumerable<CardKeyword> keywords)
    {
        var restored = new HashSet<CardKeyword>(keywords);
        _keywordOverride = restored.SetEquals(CanonicalKeywords) ? null : restored;
    }

    private static object SubtractNumeric(object left, object right, Type fieldType)
    {
        if (fieldType == typeof(int))
        {
            return checked((int)left - (int)right);
        }

        if (fieldType == typeof(decimal))
        {
            return (decimal)left - (decimal)right;
        }

        throw new InvalidOperationException(
            $"Unsupported numeric upgrade field type {fieldType.FullName}.");
    }

    protected void ReduceEnergyCost(int amount)
    {
        AssertMutable();
        _energyCostUpgradeDelta += amount;
    }

    /// <summary>Permanent energy-cost upgrade used by card enchantments such as TezcatarasEmber.</summary>
    internal void ReduceEnergyCostFromEnchantment(int amount) => ReduceEnergyCost(amount);

    protected void AddKeyword(CardKeyword keyword)
    {
        AssertMutable();
        _keywordOverride = new HashSet<CardKeyword>(LocalKeywords) { keyword };
        if (!_isUpgrading)
        {
            (_keywordsAddedFromOutside ??= new HashSet<CardKeyword>()).Add(keyword);
            if (_keywordsRemovedFromOutside is not null &&
                _keywordsRemovedFromOutside.Remove(keyword) &&
                _keywordsRemovedFromOutside.Count == 0)
            {
                _keywordsRemovedFromOutside = null;
            }
        }
    }

    internal void AddKeywordInternal(CardKeyword keyword) => AddKeyword(keyword);

    protected void RemoveKeyword(CardKeyword keyword)
    {
        AssertMutable();
        var updated = new HashSet<CardKeyword>(LocalKeywords);
        updated.Remove(keyword);
        _keywordOverride = updated;
        if (!_isUpgrading)
        {
            (_keywordsRemovedFromOutside ??= new HashSet<CardKeyword>()).Add(keyword);
            if (_keywordsAddedFromOutside is not null &&
                _keywordsAddedFromOutside.Remove(keyword) &&
                _keywordsAddedFromOutside.Count == 0)
            {
                _keywordsAddedFromOutside = null;
            }
        }
    }

    internal void RemoveKeywordInternal(CardKeyword keyword) => RemoveKeyword(keyword);

    public void AssignOwner(Player owner)
    {
        AssertMutable();
        Owner = owner;
    }

    internal void AssignOwnerInternal(Player? owner)
    {
        AssertMutable();
        Owner = owner!;
    }

    public void GiveToAnotherPlayer(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        AssertMutable();
        Owner = player;
    }

    internal void AssignPileInternal(CardPile? pile)
    {
        AssertMutable();
        Pile = pile;
    }

    internal void AttachEnchantment(EnchantmentModel enchantment)
    {
        ArgumentNullException.ThrowIfNull(enchantment);
        AssertMutable();
        if (_enchantments is { Count: > 0 })
        {
            throw new InvalidOperationException($"{Id} is already enchanted.");
        }

        enchantment.AssignOwnerCard(this);
        (_enchantments ??= new List<EnchantmentModel>(1)).Add(enchantment);
    }

    internal void AttachAffliction(AfflictionModel affliction, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(affliction);
        AssertMutable();
        if (_affliction is not null)
        {
            throw new InvalidOperationException($"{Id} is already afflicted.");
        }

        affliction.Attach(this, amount);
        _affliction = affliction;
    }

    internal void ClearAfflictionInternal()
    {
        AssertMutable();
        _affliction?.Clear();
        _affliction = null;
    }

    /// <summary>Manual play applies both global prevention and the card's own playability rule.</summary>
    public bool CanPlay(out UnplayableReason reason)
    {
        reason = UnplayableReason.None;
        if (HasKeyword(CardKeyword.Unplayable))
        {
            reason |= UnplayableReason.HasUnplayableKeyword;
        }

        if (CombatState is { } combatState && !Hook.ShouldPlay(combatState, this, isAutoPlay: false))
        {
            reason |= UnplayableReason.BlockedByHook;
        }

        if (TargetType == TargetType.AnyAlly &&
            CombatState is { } allyState &&
            CombatTargetCandidates.ForCard(allyState, Owner, TargetType).Count == 0)
        {
            reason |= UnplayableReason.NoLivingAllies;
        }

        if (Owner.PlayerCombatState!.Energy < EnergyCost)
        {
            reason |= UnplayableReason.EnergyCostTooHigh;
        }

        if (Owner.PlayerCombatState!.Stars < StarCost)
        {
            reason |= UnplayableReason.StarCostTooHigh;
        }

        if (!IsPlayable)
        {
            reason |= UnplayableReason.BlockedByCardLogic;
        }

        return reason == UnplayableReason.None;
    }

    private (int energySpent, int starsSpent) SpendResources(
        int resolvedEnergyCost,
        int resolvedStarCost)
    {
        AssertMutable();
        PlayerCombatState combatState = Owner.PlayerCombatState!;
        int energyToSpend = IsXEnergyCost
            ? combatState.Energy
            : Math.Max(0, Math.Min(resolvedEnergyCost, combatState.Energy));
        // Native SpendEnergy stores the X capture before spending, including zero.
        CaptureEnergyXValue(energyToSpend);
        if (energyToSpend > 0 && CombatState is CombatState concreteState &&
            concreteState.IsLiveCombat())
            concreteState.SemanticHistory.RecordEnergySpent(concreteState, Owner, energyToSpend);
        combatState.LoseEnergy(energyToSpend);
        int starsToSpend = Math.Max(0, Math.Min(resolvedStarCost, combatState.Stars));
        combatState.LoseStars(starsToSpend);
        return (energyToSpend, starsToSpend);
    }

    /// <summary>Native Whispering Earring spends while the card is still in hand, before free autoplay.</summary>
    internal async Task<PrepaidXCapture> PrepayResourcesForAutoplayAsync()
    {
        AssertMutable();
        if (Pile?.Type != PileType.Hand)
            throw new InvalidOperationException("Prepaid autoplay requires a card in hand.");
        ICombatState combatState = CombatState ?? throw new InvalidOperationException("Card has no combat state.");
        PlayerCombatState playerState = Owner.PlayerCombatState!;

        int resolvedEnergyCost = ResolveEnergyCost(out _);
        int energyToSpend = IsXEnergyCost
            ? playerState.Energy
            : Math.Max(0, Math.Min(resolvedEnergyCost, playerState.Energy));
        // Native SpendResources resolves both amounts before either spending hook runs.
        int resolvedStarCost = ResolveStarCost();
        int starsToSpend = Math.Max(0, Math.Min(resolvedStarCost, playerState.Stars));
        // Native SpendEnergy stores the X capture; the following AutoPlay passes skipXCapture: true.
        CaptureEnergyXValue(energyToSpend);
        if (energyToSpend > 0 && combatState is CombatState concreteState && concreteState.IsLiveCombat())
            concreteState.SemanticHistory.RecordEnergySpent(concreteState, Owner, energyToSpend);
        playerState.LoseEnergy(energyToSpend);
        // Native SpendEnergy invokes this hook even for zero energy spent.
        await Hook.AfterEnergySpent(combatState, this, energyToSpend);

        playerState.LoseStars(starsToSpend);
        if (starsToSpend > 0)
            await Hook.AfterStarsSpent(combatState, starsToSpend, Owner);

        return new PrepaidXCapture(
            IsXEnergyCost ? energyToSpend : null,
            IsXStarCost ? starsToSpend : null);
    }

    /// <summary>决定出牌后卡牌去哪个牌堆。逐字移植默认实现（Power 卡直接离开战斗,其余进弃牌堆）。</summary>
    protected virtual CardLocation GetResultLocationForCardPlay()
    {
        if (IsDupe)
        {
            return new CardLocation(Owner, PileType.None, CardPilePosition.Bottom);
        }

        if (Type == CardType.Power)
        {
            return new CardLocation(Owner, PileType.None, CardPilePosition.Bottom);
        }

        if (ExhaustOnNextPlay || HasKeyword(CardKeyword.Exhaust))
        {
            ExhaustOnNextPlay = false;
            return new CardLocation(Owner, PileType.Exhaust, CardPilePosition.Bottom);
        }

        return new CardLocation(Owner, PileType.Discard, CardPilePosition.Bottom);
    }

    protected virtual Task OnPlay(CardPlay cardPlay) => Task.CompletedTask;

    private CardModel? _transformIntoAfterPlay;

    /// <summary>原版 v0.113.1 <c>TransformIntoAfterPlay</c>：只在 <see cref="OnPlay"/> 中设置；该次打出的
    /// AfterCardPlayed 之后把本卡变形为它，变形成功则中止剩余重放，结果牌堆改用变形后的卡。OnPlay 之外设置会被忽略。</summary>
    public CardModel? TransformIntoAfterPlay
    {
        get => _transformIntoAfterPlay;
        protected set
        {
            AssertMutable();
            _transformIntoAfterPlay = value;
        }
    }

    /// <summary>原版 <c>AfterThisWasTransformedInto</c>：本卡被变形为 <paramref name="card"/> 之后调用。</summary>
    public void AfterThisWasTransformedInto(CardModel card) => AfterThisWasTransformedIntoInternal(card);

    protected virtual void AfterThisWasTransformedIntoInternal(CardModel card)
    {
    }

    /// <summary>原版 <c>AfterThisWasTransformedFrom</c>：本卡由 <paramref name="card"/> 变形而来之后调用。</summary>
    public virtual void AfterThisWasTransformedFrom(CardModel card)
    {
    }

    /// <summary>原版 <c>CardModel.EndOfTurnCleanup</c> 的逐卡部分：清掉本回合临时状态（免费、保留、狡诈、
    /// 本回合费用覆写与增减、下次打出消耗）。完整 CardEnergyCost 修饰符链仍按偏离 #32 窄化。</summary>
    public void EndOfTurnCleanup()
    {
        ClearTemporaryFreeThisTurn();
        ClearTemporaryRetainThisTurn();
        ClearTemporarySlyThisTurn();
        ClearTemporaryCostOverrideThisTurn();
        ClearTemporaryCostOverrideThisTurnOrUntilPlayed();
        ClearTemporaryStarCostOverrideThisTurn();
        ClearEnergyCostThisTurn();
        ExhaustOnNextPlay = false;
    }

    /// <summary>原版 v0.113.1 <c>IsAllowedInRun</c>：单人局排除仅多人卡，极速模式排除禁卡。</summary>
    public bool IsAllowedInRun(Runs.IRunState runState)
    {
        ArgumentNullException.ThrowIfNull(runState);
        if (runState.Players.Count <= 1 && IsMultiplayerOnly)
        {
            return false;
        }

        if (runState.GameMode == Runs.GameMode.Blitz && !IsAllowedInBlitz)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 出牌总控,对应游戏 <c>CardModel.OnPlayWrapper</c> 的精简版。不在内部自检 <see cref="CanPlay"/>——
    /// 真实游戏的 OnPlayWrapper 同样不做这个检查,可玩性门禁是调用方（UI 或 CombatEngine.PlayCardAsync）的职责,
    /// 这样才能保留"强制出牌"路径（如未来的自动出牌 power）：能量不足时仍会执行,只是 SpendResources 会把花费
    /// 钳制到当前可用能量,不会扣成负数。
    /// </summary>
    public Task PlayAsync(Creature? target) => PlayWithResultAsync(target);

    /// <summary>Plays the card and returns the first resolved play for reporting consumers.</summary>
    public Task<CardPlay?> PlayWithResultAsync(Creature? target) =>
        PlayInternalAsync(target, isAutoPlay: false);

    internal Task AutoPlayAsync(Creature? target) => AutoPlayWithResultAsync(target);

    internal Task<CardPlay?> AutoPlayWithResultAsync(Creature? target) =>
        PlayInternalAsync(target, isAutoPlay: true);
    internal Task<CardPlay?> AutoPlayPayingCostsWithResultAsync(Creature? target) =>
        PlayInternalAsync(target, isAutoPlay: true, spendResources: true);
    internal Task<CardPlay?> AutoPlayPrevalidatedWithResultAsync(
        Creature? target,
        PrepaidXCapture? prepaidXCapture = null) =>
        PlayInternalAsync(target, isAutoPlay: true, shouldPlayPrevalidated: true,
            prepaidXCapture: prepaidXCapture);


    internal async Task MoveToResultPileWithoutPlaying(ICombatState combatState)
    {
        if (IsDupe)
        {
            CardPileCmd.Remove(this);
            return;
        }

        if (ExhaustOnNextPlay || HasKeyword(CardKeyword.Exhaust))
        {
            await CardPileCmd.Exhaust(combatState, this);
            return;
        }

        Player originalOwner = Owner;
        bool departedHand = Pile?.Type == PileType.Hand;
        CardPileCmd.Add(this, PileType.Discard);
        await CardPileCmd.NotifyHandDeparture(combatState, originalOwner, departedHand);
    }

    private async Task<CardPlay?> PlayInternalAsync(
        Creature? target,
        bool isAutoPlay,
        bool shouldPlayPrevalidated = false,
        bool spendResources = false,
        PrepaidXCapture? prepaidXCapture = null)
    {
        AssertMutable();
        ICombatState combatState = CombatState ?? throw new InvalidOperationException("Card has no combat state.");
        if (!shouldPlayPrevalidated && !Hook.ShouldPlay(combatState, this, isAutoPlay))
        {
            if (isAutoPlay)
            {
                await MoveToResultPileWithoutPlaying(combatState);
            }

            return null;
        }

        // Native CardCmd.AutoPlay(skipXCapture: false) captures current energy after its playability
        // checks. Paid autoplays capture in SpendResources; Whispering Earring captured while prepaying.
        if (isAutoPlay && !spendResources && prepaidXCapture is null)
        {
            CaptureEnergyXValue(Owner.PlayerCombatState!.Energy);
        }

        ICombatObserver? observer = (combatState as CombatState)?.Observer;
        using IDisposable? rngScope = (combatState as CombatState)?.BeginCardRngScope(this);
        try
        {
            observer?.CardPlayStarted(this, target);
            CardPlay? firstPlay = await PlayAfterObserverStartedAsync(
                combatState,
                target,
                isAutoPlay,
                spendResources,
                prepaidXCapture);
            observer?.CardPlayFinished(this, target, firstPlay);
            return firstPlay;
        }
        catch
        {
            (combatState as CombatState)?.Engine?.CancelRequestedEndPlayerTurn();
            TryAbortCardPlay(observer, this, target);
            throw;
        }
    }

    private async Task<CardPlay?> PlayAfterObserverStartedAsync(
        ICombatState combatState,
        Creature? target,
        bool isAutoPlay,
        bool spendResources,
        PrepaidXCapture? prepaidXCapture)
    {
        Player originalOwner = Owner;

        PlayerCombatState playerCombatState = Owner.PlayerCombatState!;
        int resolvedEnergyCost = ResolveEnergyCost(out _);
        int resolvedStarCost = ResolveStarCost();
        int energyValue = IsXEnergyCost
            ? playerCombatState.Energy
            : Math.Max(0, resolvedEnergyCost);
        int starValue = Math.Max(0, resolvedStarCost);
        CardPileCmd.Add(this, PileType.Play);
        (int energySpent, int starsSpent) = isAutoPlay && !spendResources
            ? (0, 0)
            : SpendResources(
                resolvedEnergyCost,
                resolvedStarCost);
        if (energySpent > 0)
        {
            await Hook.AfterEnergySpent(combatState, this, energySpent);
        }
        if (starsSpent > 0)
        {
            await Hook.AfterStarsSpent(combatState, starsSpent, Owner);
        }
        var resources = new ResourceInfo(energySpent, energyValue, starsSpent, starValue)
        {
            CapturedEnergyXValue = prepaidXCapture?.Energy,
            CapturedStarXValue = prepaidXCapture?.Stars,
        };
        CardLocation resultLocation = Hook.ModifyCardPlayResultLocation(
            combatState,
            this,
            isAutoPlay,
            resources,
            GetResultLocationForCardPlay(),
            out IReadOnlyList<AbstractModel> resultLocationModifiers);
        await Hook.AfterModifyingCardPlayResultLocation(this, resultLocation, resultLocationModifiers);

        int enchantedPlayCount = BaseReplayCount + 1;
        if (_enchantments is { } enchantmentsForCount)
        {
            for (int i = 0; i < enchantmentsForCount.Count; i++)
            {
                enchantedPlayCount = enchantmentsForCount[i].EnchantPlayCount(enchantedPlayCount);
            }
        }

        int playCount = Hook.ModifyCardPlayCount(
            combatState,
            this,
            enchantedPlayCount,
            target,
            out List<AbstractModel> playCountModifiers);
        await Hook.AfterModifyingCardPlayCount(combatState, this, playCountModifiers);
        if (Owner.Creature.IsDead)
        {
            return null;
        }

        CardPlay? firstPlay = null;
        // 原版 v0.113.1：OnPlay 之外设置的 TransformIntoAfterPlay 记错误日志并忽略。
        _transformIntoAfterPlay = null;
        CardModel resultCard = this;
        playerCombatState.CardOrPotionEffectDepth++;
        try
        {
            for (int playIndex = 0; playIndex < playCount; playIndex++)
            {
                // 原版 OnPlayWrapper：每次打出前战斗已结束或正在结束就停止，setup 窗口也不豁免。
                // #686：Burst 重放前，上一次打出的 AfterCardPlayed 可能已打死最后一个敌人。
                if (combatState.IsOverOrEnding())
                {
                    break;
                }

                int combatPlayId = combatState is CombatState concreteForPlayId
                    ? concreteForPlayId.SemanticHistory.AllocateCardPlayId()
                    : 0;
                var cardPlay = new CardPlay
                {
                    Card = this,
                    Player = Owner,
                    Target = target,
                    ResultPile = resultLocation.PileType,
                    Resources = resources,
                    IsAutoPlay = isAutoPlay,
                    PlayIndex = playIndex,
                    PlayCount = playCount,
                    PlayOrdinal = playerCombatState.CardPlaysStartedThisTurn + 1,
                    CombatPlayId = combatPlayId,
                };
                firstPlay ??= cardPlay;
                await Hook.BeforeCardPlayed(combatState, cardPlay);
                playerCombatState.RecordCardPlayStarted(cardPlay);
                await OnPlay(cardPlay);
                if (Owner.Creature.IsDead)
                {
                    return firstPlay;
                }

                if (_enchantments is { Count: > 0 })
                {
                    foreach (EnchantmentModel enchantment in _enchantments.ToArray())
                    {
                        await enchantment.OnPlay(this, cardPlay);
                        if (Owner.Creature.IsDead)
                        {
                            return firstPlay;
                        }

                        enchantment.InvokeExecutionFinished();
                    }
                }
                if (_affliction is not null)
                {
                    await _affliction.OnPlay(cardPlay);
                    if (Owner.Creature.IsDead)
                    {
                        return firstPlay;
                    }

                    _affliction.InvokeExecutionFinished();
                }
                playerCombatState.RecordCardPlayed(this, isAutoPlay);
                // 原版 CardPlayFinishedEntry.WasEthereal 取打出结束那一刻牌上的关键字。
                if (HasKeyword(CardKeyword.Ethereal) && combatState is CombatState concreteCombat)
                    concreteCombat.SemanticHistory.Record(concreteCombat,
                        CombatSemanticHistory.ActorEvent.EtherealPlayFinished, Owner);
                await Hook.AfterCardPlayed(combatState, cardPlay);
                if (Owner.Creature.IsDead)
                {
                    return firstPlay;
                }

                // 原版 v0.113.1 OnPlayWrapper：变形成功即中止剩余重放，后续落堆改用变形后的卡（#922）。
                if (_transformIntoAfterPlay is { } transformInto)
                {
                    // 原版 CardCmd.Transform(IEnumerable) 对不在牌堆的原卡抛异常；单卡模拟器版会静默返回 null，这里保持 fail-closed。
                    if (Pile is null)
                    {
                        throw new InvalidOperationException(
                            $"{GetType().Name} set TransformIntoAfterPlay but is no longer in a pile.");
                    }
                    CardModel? transformed = await CardCmd.Transform(this, transformInto);
                    if (transformed is not null)
                    {
                        _transformIntoAfterPlay = null;
                        resultCard = transformed;
                        break;
                    }
                }
            }
        }
        finally
        {
            playerCombatState.CardOrPotionEffectDepth--;
        }

        Player? ownerBeforeTransfer = null;
        // 原版比较的是出牌卡（this）的原 owner，转移的是落堆卡。
        if (resultLocation.PileType != PileType.None && !ReferenceEquals(resultLocation.Player, Owner))
        {
            ownerBeforeTransfer = Owner;
            resultCard.GiveToAnotherPlayer(resultLocation.Player);
        }

        if (resultCard.Pile?.Type == PileType.Play)
        {
            if (resultLocation.PileType == PileType.None)
            {
                CardPileCmd.Remove(resultCard);
            }
            else if (resultLocation.PileType == PileType.Exhaust)
            {
                await CardPileCmd.Exhaust(combatState, resultCard);
            }
            else
            {
                CardPileCmd.Add(resultCard, resultLocation.PileType, resultLocation.Position);
            }
        }

        if (ownerBeforeTransfer is not null)
        {
            await Hook.AfterCardOwnerChanged(combatState, resultCard, ownerBeforeTransfer);
        }

        await CardPileCmd.CheckForEmptyHand(combatState, originalOwner);
        if (TemporaryFreeUntilPlayed)
        {
            TemporaryFreeUntilPlayed = false;
        }
        TemporaryCostOverrideThisTurnOrUntilPlayed = null;
        RemoveLocalEnergyModifiers(static modifier => modifier.ClearsAfterPlay);
        ClearTemporaryStarCostOverrideThisTurn();

        return firstPlay;
    }

    private static void TryAbortCardPlay(
        ICombatObserver? observer,
        CardModel card,
        Creature? target)
    {
        try
        {
            observer?.CardPlayAborted(card, target);
        }
        catch
        {
            // fail-open: Preserve the original core or observer callback exception.
        }
    }

    protected override void DeepCloneFields()
    {
        base.DeepCloneFields();
        _localEnergyModifiers = _localEnergyModifiers is { Count: > 0 }
            ? new List<LocalEnergyModifier>(_localEnergyModifiers)
            : null;
        _keywordOverride = _keywordOverride is null ? null : new HashSet<CardKeyword>(_keywordOverride);
        _keywordsAddedFromOutside = _keywordsAddedFromOutside is { Count: > 0 }
            ? new HashSet<CardKeyword>(_keywordsAddedFromOutside)
            : null;
        _keywordsRemovedFromOutside = _keywordsRemovedFromOutside is { Count: > 0 }
            ? new HashSet<CardKeyword>(_keywordsRemovedFromOutside)
            : null;
        if (_enchantments is { Count: > 0 } sourceEnchantments)
        {
            var clonedEnchantments = new List<EnchantmentModel>(sourceEnchantments.Count);
            for (int i = 0; i < sourceEnchantments.Count; i++)
            {
                var clonedEnchantment = (EnchantmentModel)sourceEnchantments[i].MutableClone();
                clonedEnchantment.AssignOwnerCard(this);
                clonedEnchantments.Add(clonedEnchantment);
            }
            _enchantments = clonedEnchantments;
        }
        else
        {
            _enchantments = null;
        }

        if (_affliction is not null)
        {
            int amount = _affliction.Amount;
            var clone = (AfflictionModel)_affliction.MutableClone();
            _affliction = null;
            AttachAffliction(clone, amount);
        }
    }

    protected override void AfterCloned()
    {
        base.AfterCloned();
        Pile = null;
        TemporarySlyThisTurn = false;
        TemporaryFreeThisTurn = false;
        TemporaryRetainThisTurn = false;
        TemporaryFreeUntilPlayed = false;
        TemporaryFreeThisCombat = false;
        TemporaryCostOverrideThisTurn = null;
        TemporaryCostOverrideThisTurnOrUntilPlayed = null;
        TemporaryCostOverrideThisCombat = null;
        TemporaryStarCostOverrideThisTurn = null;
        ExhaustOnNextPlay = false;
        _energyCostThisTurnDelta = 0;
        RemoveLocalEnergyModifiers(static modifier =>
            modifier.Kind != LocalEnergyModifierKind.AddThisCombat);
        _deckVersion = null;
        _cloneOf = null;
        // 原版 v0.113.1 AfterCloned：出牌后变形目标与升级标记不随克隆保留。
        _transformIntoAfterPlay = null;
        _isUpgrading = false;
    }

    internal virtual void RestoreCombatCloneReferencesFrom(
        CardModel source,
        IReadOnlyDictionary<CardModel, CardModel> cardMap)
    {
        _deckVersion = source._deckVersion is not null && cardMap.TryGetValue(source._deckVersion, out CardModel? mapped)
            ? mapped
            : source._deckVersion;
        _cloneOf = source._cloneOf is not null ? cardMap[source._cloneOf] : null;
    }

    internal CardModel CloneForCombat(Player? owner)
    {
        var clone = (CardModel)ShallowMutableClone();
        clone._localEnergyModifiers = null;
        clone.DeepCloneFields();
        clone.AfterCloned();
        clone.Owner = owner!;
        clone._deckVersion = _deckVersion;
        clone._cloneOf = _cloneOf;
        if (_enchantments is { Count: > 0 } sourceEnchantments)
        {
            List<EnchantmentModel> targetEnchantments = clone._enchantments!;
            for (int i = 0; i < sourceEnchantments.Count; i++)
            {
                targetEnchantments[i].RestoreCombatCloneStateFrom(sourceEnchantments[i]);
            }
        }

        clone.TemporaryFreeThisTurn = TemporaryFreeThisTurn;
        clone.TemporaryRetainThisTurn = TemporaryRetainThisTurn;
        clone.TemporarySlyThisTurn = TemporarySlyThisTurn;
        clone.TemporaryFreeUntilPlayed = TemporaryFreeUntilPlayed;
        clone.TemporaryFreeThisCombat = TemporaryFreeThisCombat;
        clone.TemporaryCostOverrideThisTurn = TemporaryCostOverrideThisTurn;
        clone.TemporaryCostOverrideThisTurnOrUntilPlayed = TemporaryCostOverrideThisTurnOrUntilPlayed;
        clone.TemporaryCostOverrideThisCombat = TemporaryCostOverrideThisCombat;
        clone.TemporaryStarCostOverrideThisTurn = TemporaryStarCostOverrideThisTurn;
        clone._exhaustOnNextPlay = _exhaustOnNextPlay;
        clone._energyCostThisTurnDelta = _energyCostThisTurnDelta;
        clone._localEnergyModifiers = _localEnergyModifiers is { Count: > 0 }
            ? new List<LocalEnergyModifier>(_localEnergyModifiers)
            : null;
        return clone;
    }

    /// <summary>Creates a generated combat card while preserving its mutable costs and recording its source.</summary>
    public CardModel CreateClone()
    {
        AssertMutable();
        if (Pile?.Type == PileType.Deck)
        {
            throw new InvalidOperationException("Cannot create a combat clone of a persistent deck card.");
        }
        // 原版 v0.113.1 CreateClone：复制 dupe 时先回溯到 DupeOf（原卡），克隆原卡状态并以原卡为来源（#922）。
        CardModel source = IsDupe && _cloneOf is not null ? _cloneOf : this;
        CardModel clone = source.CloneForCombat(source.Owner);
        clone.ExhaustOnNextPlay = false;
        clone._deckVersion = null;
        clone._cloneOf = source;
        return clone;
    }

    /// <summary>
    /// Creates a combat-only replay copy. Dupes preserve the source's current combat state, but have no
    /// persistent-deck identity and always leave combat instead of entering a result pile.
    /// </summary>
    internal CardModel CreateDupe(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        // 原版 CreateDupe：dupe 再 dupe 时交给 DupeOf.CreateDupe；经 CreateClone 清 ExhaustOnNextPlay（#922）。
        if (IsDupe && _cloneOf is not null)
        {
            return _cloneOf.CreateDupe(owner);
        }
        var dupe = CloneForCombat(owner);
        dupe.IsDupe = true;
        dupe.ExhaustOnNextPlay = false;
        dupe._deckVersion = null;
        dupe._cloneOf = this;
        dupe._floorAddedToDeck = null;
        dupe.RemoveKeywordInternal(CardKeyword.Exhaust);
        return dupe;
    }

    internal virtual void AppendCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context)
    {
    }

    internal void AppendIntrinsicCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context)
    {
        // Called by central search dispatch, outside the overridable/reimplemented contributor.
        // Resolved costs alone hide these deltas behind temporary overrides.
        builder.Append(_energyCostUpgradeDelta);
        builder.Append(_energyCostThisCombatDelta);
        builder.Append(_energyCostThisTurnDelta);
        if (_localEnergyModifiers is { } modifiers)
        {
            builder.Append(modifiers.Count);
            for (int i = 0; i < modifiers.Count; i++)
            {
                LocalEnergyModifier modifier = modifiers[i];
                builder.Append((int)modifier.Kind);
                builder.Append(modifier.Amount);
                builder.Append(modifier.ReduceOnly);
            }
        }
        else
        {
            builder.Append(0);
        }
        builder.Append(TemporaryStarCostOverrideThisTurn ?? int.MinValue);
        AppendDowngradeKeywords(ref builder);
        builder.Append(IsDupe);
        builder.Append(ExhaustOnNextPlay);
        builder.Append(_cloneOf is not null);
        if (_cloneOf is not null)
        {
            context.AppendCardCloneOrigin(ref builder, _cloneOf);
        }
    }

    /// <summary>外部关键字增删只在降级时被读取，结果是 D = (canonical 0 级本地关键字 ∪ 外部增) − 外部删；
    /// 每次增删只把 D 加/减同一关键字，所以 D 完整决定后续行为。描述只写 D 与 canonical 是否不同及其内容。</summary>
    private void AppendDowngradeKeywords(ref CombatStateDescriptionBuilder builder)
    {
        if (_keywordsAddedFromOutside is null && _keywordsRemovedFromOutside is null)
        {
            builder.Append(false);
            return;
        }

        // 现有卡牌的 CanonicalKeywords 都是常量（不依赖升级等级），等于 0 级 canonical 的本地关键字。
        IReadOnlyCollection<CardKeyword> canonical = CanonicalKeywords;
        var downgradeKeywords = new HashSet<CardKeyword>(canonical);
        if (_keywordsAddedFromOutside is not null)
        {
            downgradeKeywords.UnionWith(_keywordsAddedFromOutside);
        }
        if (_keywordsRemovedFromOutside is not null)
        {
            downgradeKeywords.ExceptWith(_keywordsRemovedFromOutside);
        }
        if (downgradeKeywords.SetEquals(canonical))
        {
            builder.Append(false);
            return;
        }

        builder.Append(true);
        builder.Append(downgradeKeywords.Count);
        foreach (CardKeyword keyword in downgradeKeywords.OrderBy(keyword => (int)keyword))
        {
            builder.Append((int)keyword);
        }
    }

    void ICombatStateDescriptionContributor.AppendCombatStateDescription(
        ref CombatStateDescriptionBuilder builder,
        CombatStateDescriptionContext context) =>
        AppendCombatStateDescription(ref builder, context);
}

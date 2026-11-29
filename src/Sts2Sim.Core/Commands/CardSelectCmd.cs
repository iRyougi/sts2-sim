using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Models;
using Sts2Sim.Core.Runs;

namespace Sts2Sim.Core.Commands;

/// <summary>
/// 选卡命令。偏离 #92：真实游戏这是一整套 UI/多人网络同步的玩家交互系统
/// （<c>NDeckCardSelectScreen</c>/<c>NCombatPileCardSelectScreen</c> 等，含 PlayerChoiceSynchronizer 远程同步），
/// 本项目通过 <see cref="ICardSelectionDecisionSource"/> 把真实选择交给运行时/搜索策略，并在命令边界校验
/// 数量、取消、重复和候选归属。
/// </summary>
public static class CardSelectCmd
{
    private static readonly AsyncLocal<ICardSelectionDecisionSource?> ScopedSelector = new();
    private static readonly AsyncLocal<ICardSelectionTraceObserver?> ScopedTraceObserver = new();

    /// <summary>Overrides card choices only for the current asynchronous call chain. Automatic effects
    /// such as WhisperingEarring use this instead of replacing the run or combat decision source.</summary>
    internal static IDisposable PushSelector(ICardSelectionDecisionSource selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ICardSelectionDecisionSource? previous = ScopedSelector.Value;
        ScopedSelector.Value = selector;
        return new SelectorScope(previous);
    }

    /// <summary>Observes selections in the current asynchronous call chain independently of selector
    /// overrides. Nested scopes use the innermost observer and restore the enclosing observer.</summary>
    public static IDisposable PushTraceObserver(ICardSelectionTraceObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        ICardSelectionTraceObserver? previous = ScopedTraceObserver.Value;
        ScopedTraceObserver.Value = observer;
        return new TraceObserverScope(previous);
    }

    private sealed class TraceObserverScope(ICardSelectionTraceObserver? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            ScopedTraceObserver.Value = previous;
            _disposed = true;
        }
    }

    private static ICardSelectionDecisionSource ResolveSelector(ICardSelectionDecisionSource ordinarySource) =>
        ScopedSelector.Value ?? ordinarySource;

    private sealed class SelectorScope(ICardSelectionDecisionSource? previous) : IDisposable
    {
        public void Dispose() => ScopedSelector.Value = previous;
    }

    public static Task<IReadOnlyList<CardModel>> SelectCardsAsync(
        ICombatState combatState,
        Player player,
        IEnumerable<CardModel> candidates,
        int minCount,
        int maxCount,
        AbstractModel? source,
        bool cancelable = false)
    {
        ArgumentNullException.ThrowIfNull(combatState);
        return SelectCardsAsync(
            ResolveSelector(combatState.CardSelectionSource),
            player,
            candidates,
            minCount,
            maxCount,
            source,
            cancelable);
    }

    /// <summary>Selects cards outside combat through the current run driver or autonomous policy.</summary>
    public static Task<IReadOnlyList<CardModel>> SelectCardsAsync(
        IRunState runState,
        Player player,
        IEnumerable<CardModel> candidates,
        int minCount,
        int maxCount,
        AbstractModel? source,
        bool cancelable = false)
    {
        ArgumentNullException.ThrowIfNull(runState);
        ArgumentNullException.ThrowIfNull(player);
        if (!ReferenceEquals(player.RunState, runState))
        {
            throw new InvalidOperationException("Card selection player does not belong to the supplied run state.");
        }

        return SelectCardsAsync(
            ResolveSelector(runState.CardSelectionSource),
            player,
            candidates,
            minCount,
            maxCount,
            source,
            cancelable);
    }

    private static async Task<IReadOnlyList<CardModel>> SelectCardsAsync(
        ICardSelectionDecisionSource decisionSource,
        Player player,
        IEnumerable<CardModel> candidates,
        int minCount,
        int maxCount,
        AbstractModel? source,
        bool cancelable,
        bool? requireManualConfirmation = null)
    {
        ArgumentNullException.ThrowIfNull(decisionSource);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(candidates);
        if (minCount < 0 || maxCount < minCount)
        {
            throw new ArgumentOutOfRangeException(nameof(minCount));
        }

        List<CardModel> options = candidates.ToList();
        if (options.Distinct(ReferenceEqualityComparer.Instance).Count() != options.Count)
        {
            throw new InvalidOperationException("Card selection candidates must be unique instances.");
        }
        int effectiveMax = Math.Min(maxCount, options.Count);
        int effectiveMin = Math.Min(minCount, effectiveMax);
        var request = new CardSelectionRequest(
            player,
            options.AsReadOnly(),
            effectiveMin,
            effectiveMax,
            source,
            cancelable);
        ICardSelectionTraceObserver? traceObserver = ScopedTraceObserver.Value;
        traceObserver?.BeforeSelection(request);
        if (options.Count == 0)
        {
            IReadOnlyList<CardModel> empty = Array.Empty<CardModel>();
            if (decisionSource is IAutomaticCardSelectionObserver observer)
                observer.ObserveAutomaticSelection(request, empty);
            traceObserver?.AfterSelection(request, empty, automatic: true);
            return empty;
        }
        if (options.Count <= minCount && !(requireManualConfirmation ?? cancelable))
        {
            if (decisionSource is IAutomaticCardSelectionObserver observer)
                observer.ObserveAutomaticSelection(request, request.Candidates);
            traceObserver?.AfterSelection(request, request.Candidates, automatic: true);
            return request.Candidates;
        }
        IReadOnlyList<CardModel> selected =
            await decisionSource.ChooseCardsAsync(request);
        if ((!request.Cancelable && selected.Count < effectiveMin) ||
            (request.Cancelable && selected.Count != 0 && selected.Count < effectiveMin) ||
            selected.Count > effectiveMax)
        {
            throw new InvalidOperationException(
                $"Card selection returned {selected.Count} cards; expected {effectiveMin}..{effectiveMax}.");
        }

        var optionSet = new HashSet<CardModel>(options, ReferenceEqualityComparer.Instance);
        var selectedSet = new HashSet<CardModel>(ReferenceEqualityComparer.Instance);
        foreach (CardModel card in selected)
        {
            if (!optionSet.Contains(card) || !selectedSet.Add(card))
            {
                throw new InvalidOperationException(
                    "Card selection returned a duplicate or a card outside the offered candidates.");
            }
        }

        IReadOnlyList<CardModel> result = selected.ToList().AsReadOnly();
        traceObserver?.AfterSelection(request, result, automatic: false);
        return result;
    }

    /// <summary>Native pile selection: only Draw's visible choice list is sorted; automatic
    /// all-selection returns the filtered pile order and never changes the underlying pile.</summary>
    public static Task<IReadOnlyList<CardModel>> FromCombatPile(
        ICombatState combatState, Player player, CardPile pile,
        int minCount, int maxCount, AbstractModel? source,
        Func<CardModel, bool>? filter = null, bool cancelable = false,
        bool? requireManualConfirmation = null)
    {
        // 原版 CardSelectCmd.FromCombatPile：IsEnding 之外另查玩家已死（#1049）。
        if (combatState.IsEnding() || player.Creature.IsDead)
            return Task.FromResult<IReadOnlyList<CardModel>>(Array.Empty<CardModel>());
        IEnumerable<CardModel> candidates = pile.Cards.Where(filter ?? (_ => true));
        List<CardModel> options = candidates.ToList();
        bool manual = requireManualConfirmation ?? (minCount != maxCount);
        // 原版 MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromCombatPile：orderby x.Rarity, x（走 CardModel.CompareTo）。
        if (pile.Type == PileType.Draw && (manual || options.Count > minCount))
            candidates = options.OrderBy(card => card.Rarity).ThenBy(card => card);
        else
            candidates = options;
        return SelectCardsAsync(ResolveSelector(combatState.CardSelectionSource), player,
            candidates, minCount, maxCount, source, cancelable, requireManualConfirmation ?? (minCount != maxCount));
    }

    public static Task<IReadOnlyList<CardModel>> FromSimpleGrid(
        ICombatState combatState, Player player, IEnumerable<CardModel> candidates,
        int minCount, int maxCount, AbstractModel? source,
        bool cancelable = false, bool? requireManualConfirmation = null)
    {
        if (combatState.IsEnding())
            return Task.FromResult<IReadOnlyList<CardModel>>(Array.Empty<CardModel>());
        return SelectCardsAsync(ResolveSelector(combatState.CardSelectionSource), player,
            candidates, minCount, maxCount, source, cancelable, requireManualConfirmation ?? (minCount != maxCount));
    }

    /// <summary>Reward grids also use IsEnding, allowing selection outside combat.</summary>
    public static Task<IReadOnlyList<CardModel>> FromSimpleGridForRewards(
        Player player, IEnumerable<CardModel> candidates, int minCount, int maxCount,
        AbstractModel? source, bool cancelable = false, bool? requireManualConfirmation = null)
    {
        if (player.Creature.CombatState?.IsEnding() == true)
            return Task.FromResult<IReadOnlyList<CardModel>>(Array.Empty<CardModel>());
        return SelectCardsAsync(ResolveSelector(player.RunState.CardSelectionSource), player,
            candidates, minCount, maxCount, source, cancelable, requireManualConfirmation ?? (minCount != maxCount));
    }

    public static async Task<CardModel?> FromHandForUpgrade(
        ICombatState combatState, Player player, AbstractModel? source)
    {
        if (combatState.IsOverOrEnding()) return null;
        return (await SelectCardsAsync(combatState, player,
            player.PlayerCombatState!.Hand.Cards.Where(card => card.IsUpgradable),
            1, 1, source)).FirstOrDefault();
    }

    public static Task<IReadOnlyList<CardModel>> FromDeckForTransformation(Player player, int count, AbstractModel? source = null) =>
        SelectCardsAsync(player.RunState, player,
            player.Deck.Cards.Where(card => card.Type != CardType.Quest && card.IsTransformable),
            count, count, source);

    public static Task<IReadOnlyList<CardModel>> FromDeckForUpgrade(Player player, int count, AbstractModel? source = null) =>
        SelectCardsAsync(player.RunState, player,
            player.Deck.Cards.Where(card => card.IsUpgradable), count, count, source);

    /// <summary>原版 <c>CardSelectCmd.FromDeckForRemoval(player, prefs, filter)</c>：可移除的牌再过可选
    /// <paramref name="filter"/>，诅咒排前，其余按牌组顺序。</summary>
    public static Task<IReadOnlyList<CardModel>> FromDeckForRemoval(
        Player player, int count, AbstractModel? source = null, Func<CardModel, bool>? filter = null) =>
        SelectCardsAsync(player.RunState, player,
            player.Creature.IsDead ? Array.Empty<CardModel>() :
                player.Deck.Cards.Where(card => card.IsRemovable && (filter is null || filter(card)))
                    .OrderBy(card => card.Type == CardType.Curse ? 0 : 1),
            count, count, source);

    /// <summary>Each candidate is the first card of a complete visible bundle, chosen atomically.</summary>
    public static async Task<IReadOnlyList<CardModel>> FromChooseABundleScreen(
        Player player, IReadOnlyList<IReadOnlyList<CardModel>> bundles, AbstractModel source)
    {
        if (player.Creature.CombatState?.IsEnding() == true)
            return Array.Empty<CardModel>();
        if (bundles.Count == 0 || bundles.Any(bundle => bundle.Count == 0))
            throw new ArgumentException("Bundle selection requires nonempty bundles.", nameof(bundles));
        var options = bundles.Select(bundle => (IReadOnlyList<CardModel>)bundle.ToArray()).ToArray();
        var representatives = options.Select(bundle => bundle[0]).ToArray();
        var request = new CardSelectionRequest(player, representatives, 1, 1, source,
            Bundles: options);
        ICardSelectionTraceObserver? traceObserver = ScopedTraceObserver.Value;
        traceObserver?.BeforeSelection(request);
        IReadOnlyList<CardModel> selected = await ResolveSelector(player.RunState.CardSelectionSource)
            .ChooseCardsAsync(request);
        int index = selected.Count == 1
            ? Array.FindIndex(representatives, card => ReferenceEquals(card, selected[0])) : -1;
        if (index < 0)
            throw new InvalidOperationException("Bundle selection must return exactly one offered bundle representative.");
        traceObserver?.AfterSelection(request, options[index], automatic: false);
        return options[index];
    }

    /// <summary>Selects an exact number of cards from the player's current hand for a discard effect.</summary>
    public static Task<IReadOnlyList<CardModel>> FromHandForDiscard(
        ICombatState combatState,
        Player player,
        int count,
        AbstractModel? source)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        PlayerCombatState state = player.PlayerCombatState
            ?? throw new InvalidOperationException("Discard selection requires an active combat.");
        return FromHand(
            combatState,
            player,
            state.Hand.Cards,
            count,
            count,
            source);
    }

    /// <summary>原版 <c>CardSelectCmd.FromHand</c>：从手牌选牌。战斗已结束或正在结束（例如这张牌刚打死
    /// 最后一个敌人）时直接返回空，不产生选牌，调用方的后续效果也随之跳过。
    /// 牌堆/网格入口只检查 IsEnding；三选一没有结束守卫，不能把守卫加到 <see cref="SelectCardsAsync(ICombatState, Player, IEnumerable{CardModel}, int, int, AbstractModel?, bool)"/> 上。</summary>
    public static Task<IReadOnlyList<CardModel>> FromHand(
        ICombatState combatState,
        Player player,
        IEnumerable<CardModel> candidates,
        int minCount,
        int maxCount,
        AbstractModel? source,
        bool cancelable = false)
    {
        ArgumentNullException.ThrowIfNull(combatState);
        // 原版 CardSelectCmd.FromHand：IsOverOrEnding 之外另查玩家已死（#1049）。
        if (combatState.IsOverOrEnding() || player.Creature.IsDead)
        {
            return Task.FromResult<IReadOnlyList<CardModel>>(Array.Empty<CardModel>());
        }

        return SelectCardsAsync(combatState, player, candidates, minCount, maxCount, source, cancelable);
    }
}

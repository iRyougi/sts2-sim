using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Gold;
using Sts2Sim.Core.Entities.Merchant;
using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Hooks;
using Sts2Sim.Core.Models;
using Sts2Sim.Core.Runs;
using Sts2Sim.Core.Rewards;
using System.Diagnostics.CodeAnalysis;

namespace Sts2Sim.Core.Rooms;

/// <summary>Merchant room inventory and purchase operations.</summary>
public sealed class MerchantRoom : AbstractRoom
{
    private readonly SemaphoreSlim _purchaseGate = new(1, 1);
    private readonly Dictionary<Player, MerchantInventory> _inventories = new();
    private RunState? _inventoryRunState;
    private Player? _displayPlayer;
    private bool _isActive;
    private readonly object _rewardLock = new();
    private readonly Queue<RewardsSet> _rewardOffers = new();
    private Func<RewardsSet, Task>? _entryRewardResolver;
    private int _entryRewardResolutionDepth;

    public bool HasPendingRewards
    {
        get { lock (_rewardLock) return _rewardOffers.Any(HasUnresolvedRewards); }
    }

    internal bool IsResolvingEntryRewards => _entryRewardResolver is not null;

    // Native RewardsSet.Offer waits inside the entry hook's purchase. Bind only
    // while entering; ordinary player purchases keep the pending-offer adaptation.
    internal IDisposable BeginEntryRewardResolution(Func<RewardsSet, Task> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        Func<RewardsSet, Task>? previous = _entryRewardResolver;
        _entryRewardResolver = resolver;
        return new EntryRewardResolutionScope(this, previous);
    }

    internal async Task ResolveEntryRewardOfferAsync(RewardsSet rewards)
    {
        Func<RewardsSet, Task>? resolver = _entryRewardResolver;
        if (resolver is null) return;
        _entryRewardResolutionDepth++;
        try
        {
            await resolver(rewards);
            if (HasUnresolvedRewards(rewards))
                throw new InvalidOperationException("Entry reward selection left unresolved merchant rewards.");
        }
        finally
        {
            _entryRewardResolutionDepth--;
        }
    }

    private void ThrowIfResolvingEntryRewards()
    {
        if (_entryRewardResolutionDepth != 0)
            throw new InvalidOperationException("Resolve merchant entry rewards before purchasing or leaving.");
    }

    private sealed class EntryRewardResolutionScope(
        MerchantRoom owner, Func<RewardsSet, Task>? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner._entryRewardResolver = previous;
        }
    }

    internal bool CanOfferRewards(Player player) => _isActive &&
        ReferenceEquals(_inventoryRunState, player.RunState) && _inventories.ContainsKey(player) &&
        ReferenceEquals(player.RunState.CurrentRoom, this);

    internal bool TryOfferRewardsFromCurrentMerchant(IRunState runState, RewardsSet rewards)
    {
        if (!ReferenceEquals(runState, rewards.Player.RunState) || !CanOfferRewards(rewards.Player)) return false;
        lock (_rewardLock) _rewardOffers.Enqueue(rewards);
        return true;
    }

    internal bool TryDequeuePendingRewardOffer([NotNullWhen(true)] out RewardsSet? rewards)
    {
        lock (_rewardLock)
        {
            while (_rewardOffers.TryPeek(out var first) && !HasUnresolvedRewards(first)) _rewardOffers.Dequeue();
            // Keep the active offer until resolved so direct purchases and exits remain gated.
            return _rewardOffers.TryPeek(out rewards);
        }
    }

    private static bool HasUnresolvedRewards(RewardsSet rewards) => !rewards.Gold.IsResolved ||
        !rewards.Card.IsResolved || rewards.Potion is { IsResolved: false } ||
        rewards.Relic is { IsResolved: false } || rewards.ExtraRewards.Any(reward => !reward.IsResolved);

    public override RoomType RoomType => RoomType.Shop;

    /// <summary>Headless equivalent of the shop window covering the merchant target button.</summary>
    public bool IsInventoryOpen { get; set; }

    // MegaCrit.Sts2.Core.Models.Potions.FoulPotion.GetFoulPotionMerchantTarget: checks !inventory.IsOpen, not pending rewards.
    public bool IsMerchantTargetAvailable(Player player) => _isActive && !IsInventoryOpen &&
        ReferenceEquals(_inventoryRunState, player.RunState) && _inventories.ContainsKey(player) &&
        ReferenceEquals(player.RunState.CurrentRoom, this);

    public override ModelId? ModelId => null;

    /// <summary>Presentation inventory remains the first player, preserving the existing single-inventory decision API.</summary>
    public MerchantInventory Inventory => InventoryFor(_displayPlayer
        ?? throw new InvalidOperationException("Merchant inventory has not been generated."));

    /// <summary>Gets the stock generated for one player when this merchant was entered.</summary>
    public MerchantInventory InventoryFor(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return _inventories.GetValueOrDefault(player)
            ?? throw new InvalidOperationException("Merchant inventory has not been generated for this player.");
    }

    internal MerchantRoom CloneForRun(
        RunState runState, Func<Player, Player> mapPlayer,
        Func<MerchantInventory, MerchantInventory> mapInventory,
        Func<RewardsSet, RewardsSet> mapOffer,
        Action<AbstractRoom, AbstractRoom> registerRoom)
    {
        if (_purchaseGate.CurrentCount != 1 || _entryRewardResolver is not null)
            throw new RunCloneNotSupportedException(RunCloneRejectionReason.PendingCallback,
                "Merchant purchase or entry reward resolution is still executing.");
        var clone = new MerchantRoom
        {
            _inventoryRunState = _inventoryRunState is null ? null : runState,
            _displayPlayer = _displayPlayer is null ? null : mapPlayer(_displayPlayer),
            _isActive = _isActive,
            IsInventoryOpen = IsInventoryOpen,
        };
        registerRoom(this, clone);
        clone.CopyEntryStateFrom(this);
        foreach ((Player player, MerchantInventory inventory) in _inventories)
            clone._inventories.Add(mapPlayer(player), mapInventory(inventory));
        lock (_rewardLock)
            foreach (RewardsSet offer in _rewardOffers)
                clone._rewardOffers.Enqueue(mapOffer(offer));
        return clone;
    }

    public override async Task EnterInternal(RunState? runState)
    {
        ArgumentNullException.ThrowIfNull(runState);
        if (runState.GameMode == GameMode.Blitz)
            throw new NotSupportedException("Blitz merchant choices are unsupported.");
        ThrowIfResolvingEntryRewards();
        await _purchaseGate.WaitAsync();
        try
        {
            if (HasPendingRewards) throw new InvalidOperationException("Cannot reenter a merchant with unresolved rewards.");
            lock (_rewardLock) _rewardOffers.Clear();
            _inventories.Clear();
            foreach (Player player in runState.Players)
            {
                _inventories.Add(player, MerchantInventory.Generate(player));
            }
            _inventoryRunState = runState;
            _displayPlayer = runState.Players[0];
            _isActive = true;
        }
        finally
        {
            _purchaseGate.Release();
        }
    }

    public Task Buy(MerchantCardEntry entry, Player player) => BuyWithPriceAsync(entry, player, ignoreCost: false);

    public Task Buy(MerchantCardEntry entry, Player player, bool ignoreCost) =>
        BuyWithPriceAsync(entry, player, ignoreCost);

    /// <summary>Buys a card and returns the charged price for reporting consumers.</summary>
    public Task<int> BuyWithPriceAsync(MerchantCardEntry entry, Player player) =>
        BuyWithPriceAsync(entry, player, ignoreCost: false);

    /// <summary>Buys a card; <paramref name="ignoreCost"/> follows native OnTryPurchaseUnsynchronized (no gold check or charge).</summary>
    public async Task<int> BuyWithPriceAsync(MerchantCardEntry entry, Player player, bool ignoreCost)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(player);
        ThrowIfResolvingEntryRewards();
        await _purchaseGate.WaitAsync();
        try
        {
            MerchantInventory inventory = InventoryFor(player);
            ValidatePurchase(entry, player, inventory.Cards, ignoreCost);
            int price = ignoreCost ? 0 : entry.Price;

            var card = (CardModel)entry.Card.MutableClone();
            card.AssignOwner(player);
            await CardPileCmd.AddToDeck(card);
            await PlayerCmd.LoseGold(price, player);
            entry.MarkPurchased();
            RefillIfNeeded(entry, player, inventory);
            await Hook.AfterItemPurchased(player.RunState, player, entry, price);
            inventory.RefreshCardCreationResults();
            return price;
        }
        finally
        {
            _purchaseGate.Release();
        }
    }

    public Task Buy(MerchantRelicEntry entry, Player player) => BuyWithPriceAsync(entry, player, ignoreCost: false);

    public Task Buy(MerchantRelicEntry entry, Player player, bool ignoreCost) =>
        BuyWithPriceAsync(entry, player, ignoreCost);

    /// <summary>Buys a relic and returns the charged price for reporting consumers.</summary>
    public Task<int> BuyWithPriceAsync(MerchantRelicEntry entry, Player player) =>
        BuyWithPriceAsync(entry, player, ignoreCost: false);

    /// <summary>Buys a relic; <paramref name="ignoreCost"/> follows native OnTryPurchaseUnsynchronized.</summary>
    public async Task<int> BuyWithPriceAsync(MerchantRelicEntry entry, Player player, bool ignoreCost)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(player);
        ThrowIfResolvingEntryRewards();
        await _purchaseGate.WaitAsync();
        try
        {
            MerchantInventory inventory = InventoryFor(player);
            ValidatePurchase(entry, player, inventory.Relics, ignoreCost);
            int price = ignoreCost ? 0 : entry.Price;

            // MerchantRelicEntry.OnTryPurchaseInternal: gold is spent before the relic is obtained (#943).
            await PlayerCmd.LoseGold(price, player, GoldLossType.Spent);
            await RelicCmd.Obtain(entry.Relic, player);
            entry.MarkPurchased();
            RefillIfNeeded(entry, player, inventory);
            await Hook.AfterItemPurchased(player.RunState, player, entry, price);
            inventory.RefreshCardCreationResults();
            return price;
        }
        finally
        {
            _purchaseGate.Release();
        }
    }

    public Task Buy(MerchantPotionEntry entry, Player player) => TryBuyPotionWithPriceAsync(entry, player, ignoreCost: false);

    public Task Buy(MerchantPotionEntry entry, Player player, bool ignoreCost) =>
        TryBuyPotionWithPriceAsync(entry, player, ignoreCost);

    /// <summary>Attempts to buy a potion; failed procurement leaves the shelf and gold unchanged.</summary>
    public Task<(bool Success, int Price)> TryBuyPotionWithPriceAsync(MerchantPotionEntry entry, Player player) =>
        TryBuyPotionWithPriceAsync(entry, player, ignoreCost: false);

    /// <summary>Attempts to buy a potion; <paramref name="ignoreCost"/> follows native OnTryPurchaseUnsynchronized.</summary>
    public async Task<(bool Success, int Price)> TryBuyPotionWithPriceAsync(
        MerchantPotionEntry entry,
        Player player,
        bool ignoreCost)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(player);
        ThrowIfResolvingEntryRewards();
        await _purchaseGate.WaitAsync();
        try
        {
            MerchantInventory inventory = InventoryFor(player);
            ValidatePurchase(entry, player, inventory.Potions, ignoreCost);
            if (entry.Potion.Owner is not null)
            {
                throw new InvalidOperationException("The merchant potion already has an owner.");
            }

            int price = ignoreCost ? 0 : entry.Price;
            if (!await PotionCmd.TryToProcure(entry.Potion, player))
            {
                return (false, 0);
            }
            await PlayerCmd.LoseGold(price, player);
            entry.MarkPurchased();
            RefillIfNeeded(entry, player, inventory);
            await Hook.AfterItemPurchased(player.RunState, player, entry, price);
            inventory.RefreshCardCreationResults();
            return (true, price);
        }
        finally
        {
            _purchaseGate.Release();
        }
    }

    public Task BuyCardRemoval(CardModel cardToRemove, Player player) =>
        BuyCardRemovalWithPriceAsync(cardToRemove, player, ignoreCost: false);

    public Task BuyCardRemoval(CardModel cardToRemove, Player player, bool ignoreCost) =>
        BuyCardRemovalWithPriceAsync(cardToRemove, player, ignoreCost);

    /// <summary>Buys card removal and returns the charged price for reporting consumers.</summary>
    public Task<int> BuyCardRemovalWithPriceAsync(CardModel cardToRemove, Player player) =>
        BuyCardRemovalWithPriceAsync(cardToRemove, player, ignoreCost: false);

    /// <summary>Buys card removal; <paramref name="ignoreCost"/> follows native OnTryPurchaseUnsynchronized.</summary>
    public async Task<int> BuyCardRemovalWithPriceAsync(CardModel cardToRemove, Player player, bool ignoreCost)
    {
        ArgumentNullException.ThrowIfNull(cardToRemove);
        ArgumentNullException.ThrowIfNull(player);
        ThrowIfResolvingEntryRewards();
        await _purchaseGate.WaitAsync();
        try
        {
            MerchantCardRemovalEntry entry = InventoryFor(player).CardRemoval;
            ValidatePurchase(entry, player, new[] { entry }, ignoreCost);
            if (!player.Deck.Cards.Contains(cardToRemove))
            {
                throw new InvalidOperationException("Card is not in the player's deck.");
            }
            if (!cardToRemove.IsRemovable)
            {
                throw new InvalidOperationException("Eternal cards cannot be removed from the persistent deck.");
            }

            int price = ignoreCost ? 0 : entry.Price;
            await CardPileCmd.RemoveFromDeck(player, cardToRemove);
            player.IncrementCardRemovalsUsed();
            await PlayerCmd.LoseGold(price, player);
            entry.MarkPurchased();
            await Hook.AfterItemPurchased(player.RunState, player, entry, price);
            InventoryFor(player).RefreshCardCreationResults();
            return price;
        }
        finally
        {
            _purchaseGate.Release();
        }
    }

    private void RefillIfNeeded(MerchantEntry entry, Player player, MerchantInventory inventory)
    {
        if (Hook.ShouldRefillMerchantEntry(player.RunState, entry, player))
        {
            inventory.Restock(entry);
        }
    }

    // 原版 MerchantEntry.OnTryPurchaseUnsynchronized(inventory, ignoreCost)：ignoreCost 跳过金币检查与扣款，
    // AfterItemPurchased 收到的 goldSpent 为 0（LordsParasol 用它免费买下全店，#1047）。
    private void ValidatePurchase<TEntry>(TEntry entry, Player player, IEnumerable<TEntry> inventory, bool ignoreCost = false)
        where TEntry : MerchantEntry
    {
        if (HasPendingRewards) throw new InvalidOperationException("Resolve merchant rewards before purchasing another item.");
        if (!_isActive ||
            !ReferenceEquals(_inventoryRunState, player.RunState) ||
            !_inventories.ContainsKey(player) ||
            (_inventoryRunState.CurrentRoom is not null && !ReferenceEquals(_inventoryRunState.CurrentRoom, this)))
        {
            throw new InvalidOperationException("This player cannot purchase from the current merchant inventory.");
        }

        if (!inventory.Any(candidate => ReferenceEquals(candidate, entry)))
        {
            throw new InvalidOperationException("This item is not in the current merchant inventory.");
        }

        if (entry.Purchased)
        {
            throw new InvalidOperationException("This item has already been purchased.");
        }

        if (!ignoreCost && player.Gold < entry.Price)
        {
            throw new InvalidOperationException("Not enough gold for this purchase.");
        }
    }

    public override async Task Exit(RunState? runState)
    {
        ThrowIfResolvingEntryRewards();
        await _purchaseGate.WaitAsync();
        try
        {
            if (runState is not null && !ReferenceEquals(_inventoryRunState, runState))
            {
                throw new InvalidOperationException("Cannot exit a merchant from another run.");
            }

            if (HasPendingRewards) throw new InvalidOperationException("Cannot leave a merchant with unresolved rewards.");
            lock (_rewardLock) _rewardOffers.Clear();

            _isActive = false;
            _inventoryRunState = null;
            _displayPlayer = null;
            _inventories.Clear();
        }
        finally
        {
            _purchaseGate.Release();
        }
    }
}

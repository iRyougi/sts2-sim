namespace Sts2Sim.Core.Tests.Commands;

using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Hooks;
using Sts2Sim.Core.Models;
using Sts2Sim.Core.Runs;
using Sts2Sim.Core.ValueProps;

[Collection("ModelDb")]
public class CreatureCmdTests
{
    private sealed class FakeRunState(params AbstractModel[] listeners) : IRunState
    {
        public Sts2Sim.Core.Rooms.AbstractRoom? CurrentRoom => null;
        public IEnumerable<AbstractModel> IterateHookListeners(ICombatState? childCombatState) => listeners;

        public RunRngSet Rng { get; } = new("creature_cmd_tests");

        public Sts2Sim.Core.Entities.Ascension.AscensionManager Ascension { get; } = new(0);

        public IReadOnlyList<Player> Players => Array.Empty<Player>();
        public int TotalFloor => 0;
    }

    private sealed class MutableRunState(List<AbstractModel> listeners) : IRunState
    {
        public Sts2Sim.Core.Rooms.AbstractRoom? CurrentRoom => null;

        public IEnumerable<AbstractModel> IterateHookListeners(ICombatState? childCombatState) =>
            listeners.ToArray();

        public RunRngSet Rng { get; } = new("creature_cmd_mutable_tests");

        public Sts2Sim.Core.Entities.Ascension.AscensionManager Ascension { get; } = new(0);

        public IReadOnlyList<Player> Players => Array.Empty<Player>();
        public int TotalFloor => 0;
    }

    private sealed class FakeCombatState(IRunState runState) : ICombatState
    {
        public IEnumerable<AbstractModel> IterateHookListeners() => RunState.IterateHookListeners(this);

        public IRunState RunState { get; } = runState;

        public IReadOnlyList<Creature> Allies => Array.Empty<Creature>();

        public IReadOnlyList<Creature> Enemies => Array.Empty<Creature>();

        public IReadOnlyList<Creature> Creatures => Array.Empty<Creature>();

        public IReadOnlyList<Player> Players => Array.Empty<Player>();

        public IReadOnlyList<Creature> HittableEnemies => Array.Empty<Creature>();

        public CombatSide CurrentSide { get; set; }

        public int RoundNumber { get; set; } = 1;

        public IReadOnlyList<Creature> GetOpponentsOf(Creature creature) => Array.Empty<Creature>();

        public IReadOnlyList<Creature> GetCreaturesOnSide(CombatSide side) => Array.Empty<Creature>();

        public bool ContainsCreature(Creature creature) => false;

        public bool IsLiveCombat() => true;
    }

    private sealed class AddFlatDamage(decimal delta) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;

        public override bool ShouldReceiveCombatHooks => true;

        public override decimal ModifyDamageAdditive(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
        CardModel? cardSource,
        CardPlay? cardPlay)
        {
            return delta;
        }
    }

    private sealed class RemoveDamageModifierAfterDeath(
        Creature firstTarget,
        Creature secondTarget,
        Action removeListener) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;

        public override bool ShouldReceiveCombatHooks => true;

        public override decimal ModifyDamageAdditive(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay) => ReferenceEquals(target, secondTarget) ? -10m : 0m;

        public override Task AfterDeath(Creature target)
        {
            if (ReferenceEquals(target, firstTarget))
                removeListener();
            return Task.CompletedTask;
        }
    }

    private sealed class MultiplyBlock(decimal factor) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;

        public override bool ShouldReceiveCombatHooks => true;

        public override decimal ModifyBlockMultiplicative(
            Creature target,
            decimal amount,
            ValueProp props,
            CardModel? cardSource,
            CardPlay? cardPlay)
        {
            return factor;
        }
    }

    private sealed class RemoveListenerDuringAdditive(Action removeListener) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;

        public override bool ShouldReceiveCombatHooks => true;

        public override decimal ModifyDamageAdditive(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay)
        {
            removeListener();
            return 0m;
        }
    }

    private sealed class MultiplicativeDamageProbe : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;

        public override bool ShouldReceiveCombatHooks => true;

        public int CallCount { get; private set; }

        public override decimal ModifyDamageMultiplicative(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay)
        {
            CallCount++;
            return 2m;
        }
    }

    private sealed class RunLevelDamageProbe(List<string> calls) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;

        public override bool ShouldReceiveCombatHooks => true;

        public override decimal ModifyDamageAdditive(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay)
        {
            calls.Add("modify-damage");
            return 2m;
        }

        public override Task BeforeDamageReceived(
            Creature target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource)
        {
            calls.Add("before");
            return Task.CompletedTask;
        }

        public override decimal ModifyHpLostAfterOsty(
            Creature target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            DamagePreviewTiming timing)
        {
            calls.Add("modify-hp");
            return amount - 1m;
        }

        public override Task AfterDamageReceived(
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource)
        {
            calls.Add("after");
            return Task.CompletedTask;
        }
    }

    private static Creature MakeCreature(int hp) => Creature.CreateStandaloneForTests(hp, hp);

    private sealed class RedirectDamageProbe(Creature absorber, Creature? secondReceiver) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;
        public decimal RawAmount { get; private set; }
        public override decimal ModifyDamageAdditive(Creature? target, decimal amount, ValueProp props,
            Creature? dealer, CardModel? source, CardPlay? play) => 2m;
        public override Creature? ModifyPreBlockDamageTarget(Creature originalTarget, Creature? target,
            decimal amount, ValueProp props, Creature? dealer)
        {
            RawAmount = amount;
            return absorber;
        }
        public override Creature ModifyUnblockedDamageTarget(Creature target, decimal amount,
            ValueProp props, Creature? dealer) => secondReceiver ?? target;
    }

    [Theory]
    [InlineData(3, 0, false)]
    [InlineData(3, 4, false)]
    [InlineData(20, 4, false)]
    [InlineData(3, 0, true)]
    [InlineData(3, 4, true)]
    [InlineData(20, 4, true)]
    public async Task Damage_PreBlockAbsorptionPrecedesBlockAndOstyOverflow(int absorberHp, int block, bool redirectAgain)
    {
        Creature target = MakeCreature(30);
        Creature absorber = MakeCreature(absorberHp);
        Creature? second = redirectAgain ? MakeCreature(2) : null;
        var probe = new RedirectDamageProbe(absorber, second);
        var state = new FakeCombatState(new FakeRunState(probe));
        target.CombatState = absorber.CombatState = state;
        if (second is not null) second.CombatState = state;
        target.GainBlockInternal(block);

        // v0.115.0 空跑预览（ModifyDamage 之后的 12）与实际结果一致，且不改任何状态。
        IReadOnlyList<DamageResult> preview = CreatureCmd.GetDamageResultsPreview(
            state.RunState, state, target, 12m, ValueProp.Move, null, null, DamagePreviewTiming.Immediate);
        Assert.Equal((absorberHp, block, 30), (absorber.CurrentHp, target.Block, target.CurrentHp));

        var results = await CreatureCmd.Damage(state, [target], 10m, ValueProp.Move, null, null, null);

        int remaining = Math.Max(12 - absorberHp, 0);
        int blocked = Math.Min(block, remaining);
        int unblocked = remaining - blocked;
        Assert.Equal(preview, results);
        // v0.114.0 把修正后的伤害传给 ModifyPreBlockDamageTarget（v0.113.1 传原始的 10）。
        Assert.Equal(12m, probe.RawAmount);
        // 结果顺序：原目标 → 格挡前转移 → 格挡后转移。
        Assert.Equal(redirectAgain ? 3 : 2, results.Count);
        DamageResult original = results[0];
        Assert.Same(target, original.Receiver);
        Assert.Same(absorber, results[1].Receiver);
        Assert.Same(target, results[1].OriginalTarget);
        Assert.Equal(12, results[1].IntendedHpLoss);
        Assert.Equal(Math.Max(absorberHp - 12, 0), absorber.CurrentHp);
        DamageResult received = redirectAgain ? results[2] : original;
        Assert.Same(second ?? target, received.Receiver);
        Assert.Same(target, received.OriginalTarget);
        Assert.Equal(unblocked, received.IntendedHpLoss);
        Assert.Equal(block - blocked, target.Block);
        Assert.Equal(30 - (redirectAgain ? Math.Max(unblocked - 2, 0) : unblocked), target.CurrentHp);
        Assert.Equal(blocked, original.BlockedDamage);
        if (second is not null)
        {
            Assert.Equal(Math.Max(2 - unblocked, 0), second.CurrentHp);
            Assert.Equal(Math.Max(unblocked - 2, 0), original.IntendedHpLoss);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task LoseMaxHp_PropagatesBrightestFlameSourcePastBuffer(bool flame, bool lethal)
    {
        ModelDb.ResetForTests();
        ModelDb.Init(Sts2Sim.Core.Content.ContentRegistry.AllTypes);
        try
        {
            var run = new RunState("920-flame-buffer", new Sts2Sim.Core.Content.Acts.Overgrowth());
            var player = Player.CreateForNewRun(ModelDb.Character<Sts2Sim.Core.Models.Characters.Silent>(), run);
            run.AddPlayer(player);
            var room = new Sts2Sim.Core.Rooms.CombatRoom(() =>
                (Sts2Sim.Core.Models.Monsters.WanderingGrunt)ModelDb.Monster<Sts2Sim.Core.Models.Monsters.WanderingGrunt>().MutableClone());
            await room.Enter(run);
            var state = room.Engine.State;
            player.Creature.SetMaxHpInternal(lethal ? 1 : 70);
            player.Creature.SetCurrentHpInternal(player.Creature.MaxHp);
            var buffer = (Sts2Sim.Core.Models.Powers.BufferPower)(await PowerCmd.Apply<Sts2Sim.Core.Models.Powers.BufferPower>(
                state, player.Creature, 1, null, null))!;
            CardModel source = flame
                ? (CardModel)ModelDb.Card<Sts2Sim.Core.Models.Cards.BrightestFlame>().MutableClone()
                : (CardModel)ModelDb.Card<Sts2Sim.Core.Models.Cards.StrikeSilent>().MutableClone();
            source.AssignOwner(player);
            if (flame)
            {
                CardPileCmd.Add(source, PileType.Hand);
                await source.PlayAsync(player.Creature);
            }
            else
                await CreatureCmd.LoseMaxHp(run, player.Creature, 2m, source);

            Assert.Equal(lethal ? 1 : 68, player.Creature.MaxHp);
            Assert.Equal(flame && lethal ? 0 : lethal ? 1 : 68, player.Creature.CurrentHp);
            Assert.Equal(flame ? 1 : 0, buffer.Amount);
            Assert.Equal(flame ? lethal ? 1 : 2 : 0, player.Creature.CumulativeHpLost);
        }
        finally { ModelDb.ResetForTests(); }
    }

    [Fact]
    public async Task Damage_AbsorbsBlockFirst_ThenAppliesRemainderToHp()
    {
        var combatState = new FakeCombatState(new FakeRunState());
        Creature target = MakeCreature(30);
        target.GainBlockInternal(5m);

        IReadOnlyList<DamageResult> results =
            await CreatureCmd.Damage(combatState, new[] { target }, 8m, ValueProp.Move, null, null, null);

        Assert.Equal(0, target.Block);
        Assert.Equal(27, target.CurrentHp);
        Assert.Equal(3, results[0].UnblockedDamage);
        Assert.Equal(5, results[0].BlockedDamage);
        Assert.False(results[0].WasFullyBlocked);

        target.GainBlockInternal(7m);
        DamageResult fullyBlocked = Assert.Single(await CreatureCmd.Damage(
            combatState, [target], 3m, ValueProp.Move, null, null, null));
        Assert.True(fullyBlocked.WasFullyBlocked);
        Assert.Equal(27, target.CurrentHp);
        DamageResult unblockable = Assert.Single(await CreatureCmd.Damage(
            combatState, [target], 1m, ValueProp.Unblockable, null, null, null));
        Assert.False(unblockable.WasFullyBlocked);
    }

    [Fact]
    public async Task Damage_ModifyDamageHookIncreasesFinalAmount()
    {
        var calls = new List<string>();
        var probe = new RunLevelDamageProbe(calls);
        probe.ExecutionFinished += _ => calls.Add("finished");
        var combatState = new FakeCombatState(new FakeRunState(new AddFlatDamage(4m), probe));
        Creature target = MakeCreature(30);

        IReadOnlyList<DamageResult> results =
            await CreatureCmd.Damage(combatState, new[] { target }, 6m, ValueProp.Move, null, null, null);

        // 6 + 4 + 2（probe 的加法修正），HP 修正 -1。
        Assert.Equal(19, target.CurrentHp);
        Assert.Equal(11, results[0].UnblockedDamage);
        // 原版 v0.115.0：ModifyDamage 后立即 AfterModifyingDamageAmount，再 BeforeDamageReceived，之后重算 GetDamageResults（无头省略钩子前 VFX-only 空跑）。
        Assert.Equal(["modify-damage", "finished", "before", "finished", "modify-hp"], calls.Take(5));

        // v0.115.0：BeforeDamageReceived 中修改格挡/状态，随后重算的 GetDamageResults 必须按新状态结算。
        Creature shielded = MakeCreature(30);
        var shieldInBefore = new GainBlockInBeforeDamageProbe(4m);
        var shieldedState = new FakeCombatState(new FakeRunState(shieldInBefore));
        DamageResult recomputed = Assert.Single(
            await CreatureCmd.Damage(shieldedState, [shielded], 8m, ValueProp.Move, null, null, null));
        Assert.Equal(4, recomputed.BlockedDamage);
        Assert.Equal(4, recomputed.UnblockedDamage);
        Assert.Equal(26, shielded.CurrentHp);
        Assert.Equal(0, shielded.Block);
    }

    private sealed class GainBlockInBeforeDamageProbe(decimal block) : RelicModel
    {
        public override Sts2Sim.Core.Entities.Relics.RelicRarity Rarity => Sts2Sim.Core.Entities.Relics.RelicRarity.Common;
        public override bool ShouldReceiveCombatHooks => true;
        public override Task BeforeDamageReceived(Creature target, decimal amount, ValueProp props,
            Creature? dealer, CardModel? cardSource)
        {
            target.GainBlockInternal(block);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void ModifyDamage_ReenumeratesListenersBetweenPhases()
    {
        var listeners = new List<AbstractModel>();
        var multiplier = new MultiplicativeDamageProbe();
        var remover = new RemoveListenerDuringAdditive(() => listeners.Remove(multiplier));
        listeners.Add(remover);
        listeners.Add(multiplier);
        var combatState = new FakeCombatState(new MutableRunState(listeners));

        decimal result = Hook.ModifyDamage(
            combatState,
            null,
            null,
            10m,
            ValueProp.Move,
            null,
            null,
            out _);

        Assert.Equal(10m, result);
        Assert.Equal(0, multiplier.CallCount);
    }

    [Fact]
    public async Task Damage_ReportsKillAndOverkill_WhenLethal()
    {
        Creature target = MakeCreature(5);
        Creature secondTarget = MakeCreature(30);
        var listeners = new List<AbstractModel>();
        var modifier = new RemoveDamageModifierAfterDeath(
            target, secondTarget, () => listeners.Clear());
        listeners.Add(modifier);
        var combatState = new FakeCombatState(new MutableRunState(listeners));

        IReadOnlyList<DamageResult> results =
            await CreatureCmd.Damage(combatState, new[] { target, secondTarget }, 20m, ValueProp.Move, null, null, null);

        Assert.Equal(0, target.CurrentHp);
        Assert.True(results[0].WasTargetKilled);
        Assert.Equal(15, results[0].OverkillDamage);
        Assert.Equal(20, secondTarget.CurrentHp);
    }

    [Fact]
    public async Task GainBlock_AddsToCreatureBlock()
    {
        var combatState = new FakeCombatState(new FakeRunState());
        Creature creature = MakeCreature(30);

        decimal gained = await CreatureCmd.GainBlock(combatState, creature, 5m, ValueProp.Move, null, null);

        Assert.Equal(5, creature.Block);
        Assert.Equal(5m, gained);
    }

    [Fact]
    public async Task GainBlock_NeverGoesNegative_WhenModifierReducesBelowZero()
    {
        var combatState = new FakeCombatState(new FakeRunState(new MultiplyBlock(-10m)));
        Creature creature = MakeCreature(30);

        decimal gained = await CreatureCmd.GainBlock(combatState, creature, 5m, ValueProp.Move, null, null);

        Assert.Equal(0, creature.Block);
        Assert.Equal(0m, gained);
    }

    [Fact]
    public async Task RunLevelDamage_BrokenBlockOutsideCombat_FailsClosedAfterApplying()
    {
        var runState = new FakeRunState();
        Creature target = MakeCreature(30);
        target.GainBlockInternal(5m);

        // 战斗外格挡恒为 0（Player.AfterCombatEnd 清空）；原版此处对 null 战斗状态调 AfterBlockBroken 会抛 NRE，
        // 模拟器在结算之后显式失败。
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreatureCmd.Damage(runState, target, 8m, ValueProp.Move));

        Assert.Equal(0, target.Block);
        Assert.Equal(27, target.CurrentHp);
    }

    [Fact]
    public async Task RunLevelDamage_RunsDamageHooksInSourceOrder()
    {
        var calls = new List<string>();
        var probe = new RunLevelDamageProbe(calls);
        probe.ExecutionFinished += _ => calls.Add("finished");
        var runState = new FakeRunState(probe);
        Creature target = MakeCreature(30);

        DamageResult result = await CreatureCmd.Damage(runState, target, 8m, ValueProp.Move);

        Assert.Equal(21, target.CurrentHp);
        Assert.Equal(0, result.BlockedDamage);
        Assert.Equal(9, result.UnblockedDamage);
        Assert.Equal(
            // v0.115.0：ModifyDamage 后立即 AfterModifyingDamageAmount，再 BeforeDamageReceived，之后重算 HP 修正并结算；再 AfterCurrentHpChanged、AfterDamageReceived。
            ["modify-damage", "finished", "before", "finished", "modify-hp", "finished", "finished", "after", "finished"],
            calls);
    }

    [Fact]
    public async Task RunLevelDamage_NullArgumentsThrowBeforeMutationOrHooks()
    {
        var calls = new List<string>();
        var probe = new RunLevelDamageProbe(calls);
        var runState = new FakeRunState(probe);
        Creature target = MakeCreature(30);
        target.GainBlockInternal(5m);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => CreatureCmd.Damage(null!, target, 1m, ValueProp.Move));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => CreatureCmd.Damage(runState, null!, 1m, ValueProp.Move));

        Assert.Equal(30, target.CurrentHp);
        Assert.Equal(5, target.Block);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task RunLevelDamage_NegativeAmountThrowsBeforeMutationOrHooks()
    {
        var calls = new List<string>();
        var probe = new RunLevelDamageProbe(calls);
        var runState = new FakeRunState(probe);
        Creature target = MakeCreature(30);
        target.GainBlockInternal(5m);

        await Assert.ThrowsAsync<ArgumentException>(
            () => CreatureCmd.Damage(runState, target, -1m, ValueProp.Move));

        Assert.Equal(30, target.CurrentHp);
        Assert.Equal(5, target.Block);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task GainMaxHp_NegativeAmount_ThrowsWithoutChangingHp()
    {
        Creature creature = MakeCreature(30);

        await Assert.ThrowsAsync<ArgumentException>(() => CreatureCmd.GainMaxHp(creature, -1m));

        Assert.Equal(30, creature.MaxHp);
        Assert.Equal(30, creature.CurrentHp);
    }
}

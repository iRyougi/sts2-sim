using Sts2Sim.Core.Combat;
using Sts2Sim.Core.Commands;
using Sts2Sim.Core.Content;
using Sts2Sim.Core.Content.Acts;
using Sts2Sim.Core.Entities.Cards;
using Sts2Sim.Core.Entities.Creatures;
using Sts2Sim.Core.Entities.Players;
using Sts2Sim.Core.Entities.Powers;
using Sts2Sim.Core.Models;
using Sts2Sim.Core.Models.Cards;
using Sts2Sim.Core.Models.Characters;
using Sts2Sim.Core.Models.Monsters;
using Sts2Sim.Core.Models.Powers;
using Sts2Sim.Core.Rooms;
using Sts2Sim.Core.Runs;

namespace Sts2Sim.Core.Tests.Models.Characters;

[Collection("ModelDb")]
public sealed class FoolMelodyCardsTests : IDisposable
{
    public FoolMelodyCardsTests()
    {
        ModelDb.ResetForTests();
        ModelDb.Init(ContentRegistry.AllTypes);
    }

    public void Dispose() => ModelDb.ResetForTests();

    [Theory]
    [InlineData("lostlute_nested_first_play_and_tune_upgrade")]
    [InlineData("cholimbs_coda_cost_reduction_and_kichant")]
    [InlineData("encore_limit_and_turn_end_removal")]
    public async Task MelodyCards_CostReductionsAndNestedReentry_MatchSource(string scenario)
    {
        var run = new RunState($"fool-g3-reentry-{scenario}", new Overgrowth());
        Player player = Player.CreateForNewRun(ModelDb.Character<Silent>(), run);
        run.AddPlayer(player);

        var room = new CombatRoom(() => (TrainingDummy)ModelDb.Monster<TrainingDummy>().MutableClone());
        await room.Enter(run);
        CombatState state = room.Engine.State;
        Creature enemy = Assert.Single(state.Enemies);
        enemy.SetMaxHpInternal(400);
        enemy.SetCurrentHpInternal(400);
        PlayerCombatState pcs = player.PlayerCombatState!;
        pcs.Energy = 20;

        switch (scenario)
        {
            case "lostlute_nested_first_play_and_tune_upgrade":
                var probe = (FirstPlayCapturePower)new FirstPlayCapturePower().MutableClone();
                await PowerCmd.Apply(state, probe, player.Creature, 1m, player.Creature, null);
                await room.Engine.PlayCardAsync(player, AddToPile<LostLute>(player, PileType.Hand), null);

                // Put a Wah card on top of DrawPile so LostLute nested-autoplays it inside WahTouch's AfterCardPlayed.
                WahSweep nestedWah = AddToPile<WahSweep>(player, PileType.Draw, CardPilePosition.Top);
                WahTouch outerWah = AddToPile<WahTouch>(player, PileType.Hand);
                await room.Engine.PlayCardAsync(player, outerWah, enemy);

                // Verify outer WahTouch got IsFirstPlayThisTurn == true while nested WahSweep got false!
                (CardModel Card, bool IsFirst) innerCapture = Assert.Single(probe.Captured, x => ReferenceEquals(x.Card, nestedWah));
                (CardModel Card, bool IsFirst) outerCapture = Assert.Single(probe.Captured, x => ReferenceEquals(x.Card, outerWah));
                Assert.False(innerCapture.IsFirst);
                Assert.True(outerCapture.IsFirst);

                // Remove LostLute so later Ki/Wah plays do not autoplay from the draw pile.
                await PowerCmd.Remove(player.Creature.GetPower<LostLutePower>()!);
                foreach (CardModel c in pcs.Hand.Cards.ToList())
                    CardPileCmd.Remove(c);

                // v0.115.0 TunePower: cost 2, applies 8 (upgraded 11) TunePower; first Ki grants AimPower without RNG upgrade.
                Tune tune = AddToPile<Tune>(player, PileType.Hand);
                int energyBeforeTune = pcs.Energy;
                await room.Engine.PlayCardAsync(player, tune, null);
                Assert.Equal(energyBeforeTune - 2, pcs.Energy);
                Assert.Equal(8, player.Creature.GetPower<TunePower>()?.Amount ?? 0);
                int cardSelectionCounterBeforeKi = run.Rng.CombatCardSelection.Counter;
                StrikeFool notUpgradedByTune = AddToPile<StrikeFool>(player, PileType.Hand);
                await room.Engine.PlayCardAsync(player, AddToPile<KiWhip>(player, PileType.Hand), enemy);
                Assert.False(notUpgradedByTune.IsUpgraded);
                Assert.Equal(cardSelectionCounterBeforeKi, run.Rng.CombatCardSelection.Counter);
                Assert.Equal(8, player.Creature.GetPower<AimPower>()?.Amount ?? 0);
                StrikeFool notTuned = AddToPile<StrikeFool>(player, PileType.Hand);
                await room.Engine.PlayCardAsync(player, AddToPile<KiWhip>(player, PileType.Hand), enemy);
                Assert.False(notTuned.IsUpgraded);
                Assert.Equal(8, player.Creature.GetPower<AimPower>()?.Amount ?? 0);
                for (int i = 0; i < 6; i++)
                    AddToPile<DefendFool>(player, PileType.Draw);

                await room.Engine.EndPlayerTurnAsync();

                WahBlast blastSingleHit = AddToPile<WahBlast>(player, PileType.Hand);
                int hpBeforeBlastSingle = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, blastSingleHit, null);
                Assert.Equal(14, hpBeforeBlastSingle - enemy.CurrentHp);

                // v0.114.0 WahKi: 3x2 damage, then put 1 chosen discard card on top of the draw pile; subsequent WahBlast hits twice for 28!
                Assert.Contains(notTuned, pcs.DiscardPile.Cards);
                state.CardSelectionSource = new SpecificCardSelector(notTuned);
                int hpBeforeWahKi = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, AddToPile<WahKi>(player, PileType.Hand), enemy);
                Assert.Equal(6, hpBeforeWahKi - enemy.CurrentHp);
                Assert.Same(notTuned, pcs.DrawPile.Cards[0]);
                Assert.Empty(player.Creature.Powers.OfType<EnergyNextTurnPower>());

                int hpBeforeBlastDouble = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, AddToPile<WahBlast>(player, PileType.Hand), null);
                Assert.Equal(28, hpBeforeBlastDouble - enemy.CurrentHp);
                break;

            case "cholimbs_coda_cost_reduction_and_kichant":
                ChoLimbs choLimbs = AddToPile<ChoLimbs>(player, PileType.Hand);
                Coda coda = AddToPile<Coda>(player, PileType.Hand);
                Assert.Equal(2, choLimbs.EnergyCost);
                Assert.Equal(6, coda.EnergyCost);

                await room.Engine.PlayCardAsync(player, AddToPile<WahTouch>(player, PileType.Hand), enemy);
                Assert.Equal(0, choLimbs.EnergyCost);
                Assert.Equal(4, coda.EnergyCost);

                await room.Engine.PlayCardAsync(player, choLimbs, null);
                Assert.Equal(10, player.Creature.Block);
                Assert.Equal(2, coda.EnergyCost);

                // KiChant inspects top 3 of draw, moves chosen to Hand and discards remaining (non-Hand Sly does not autoplay).
                StrikeFool d1 = AddToPile<StrikeFool>(player, PileType.Draw, CardPilePosition.Top);
                DefendFool d2 = AddToPile<DefendFool>(player, PileType.Draw, CardPilePosition.Top);
                DefendFool d3 = AddToPile<DefendFool>(player, PileType.Draw, CardPilePosition.Top);
                state.CardSelectionSource = new SpecificCardSelector(d2);
                await room.Engine.PlayCardAsync(player, AddToPile<KiChant>(player, PileType.Hand), null);
                Assert.Contains(d2, pcs.Hand.Cards);
                Assert.Contains(d1, pcs.DiscardPile.Cards);
                Assert.Contains(d3, pcs.DiscardPile.Cards);
                Assert.Equal(0, coda.EnergyCost);

                int hpBeforeCoda = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, coda, enemy);
                // v0.115.0 Coda: 45 base damage x 1.5 (Vulnerable from WahTouch) = 67.
                Assert.Equal(67, hpBeforeCoda - enemy.CurrentHp);
                break;

            case "encore_limit_and_turn_end_removal":
                foreach (CardModel c in pcs.Hand.Cards.ToList())
                    CardPileCmd.Remove(c);
                for (int i = 0; i < 4; i++)
                    AddToPile<DefendFool>(player, PileType.Draw);

                // WahChoKi (2 cost): 8 Damage then 8 Block, draws 1, completes all 3 melodies.
                int hpBeforeWahChoKi = enemy.CurrentHp;
                int energyBeforeWahChoKi = pcs.Energy;
                await room.Engine.PlayCardAsync(player, AddToPile<WahChoKi>(player, PileType.Hand), enemy);
                Assert.Equal(energyBeforeWahChoKi - 2, pcs.Energy);
                Assert.Equal(8, player.Creature.Block);
                Assert.Equal(8, hpBeforeWahChoKi - enemy.CurrentHp);
                Assert.Single(pcs.Hand.Cards);
                Assert.Equal(3, MelodyCmd.MelodyCount(player));

                // v0.115.0 SteadyCadence: 0-cost Skill with Exhaust (removed on upgrade), draws MelodyCount (3) then LoseAll!
                SteadyCadence cadence = AddToPile<SteadyCadence>(player, PileType.Hand);
                Assert.Equal(CardType.Skill, cadence.Type);
                Assert.Equal(0, cadence.EnergyCost);
                Assert.Contains(CardKeyword.Exhaust, cadence.Keywords);
                int energyBeforeCadence = pcs.Energy;
                int hpBeforeCadence = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, cadence, null);
                Assert.Equal(energyBeforeCadence, pcs.Energy);
                Assert.Equal(hpBeforeCadence, enemy.CurrentHp);
                Assert.Equal(4, pcs.Hand.Cards.Count);
                Assert.Equal(PileType.Exhaust, cadence.Pile?.Type);
                Assert.Equal(0, MelodyCmd.MelodyCount(player));

                SteadyCadence upgradedCadence = AddToPile<SteadyCadence>(player, PileType.Hand);
                upgradedCadence.Upgrade();
                Assert.DoesNotContain(CardKeyword.Exhaust, upgradedCadence.Keywords);
                CardPileCmd.Remove(upgradedCadence);

                for (int i = 0; i < 6; i++)
                    AddToPile<DefendFool>(player, PileType.Draw);

                await room.Engine.PlayCardAsync(player, AddToPile<Encore>(player, PileType.Hand), null);
                Assert.Equal(1, player.Creature.GetPower<EncorePower>()?.DisplayAmount);

                // Can play 1 more card, then EncorePower blocks a 2nd card!
                StrikeFool allowed = AddToPile<StrikeFool>(player, PileType.Hand);
                StrikeFool blocked = AddToPile<StrikeFool>(player, PileType.Hand);
                Assert.NotNull(await room.Engine.PlayCardWithResultAsync(player, allowed, enemy));
                Assert.Equal(0, player.Creature.GetPower<EncorePower>()?.DisplayAmount);
                Assert.False(blocked.CanPlay(out _));

                CombatState cloneWithEncore = state.Clone();
                Assert.Equal(0, Assert.Single(cloneWithEncore.Players).Creature.GetPower<EncorePower>()?.DisplayAmount);

                await room.Engine.EndPlayerTurnAsync();
                Assert.Empty(player.Creature.Powers.OfType<EncorePower>());
                break;
        }
    }

    [Theory]
    [InlineData("lullaby_kiverse_songpath_violentchord_motif")]
    [InlineData("chobarbs_chokichorus_chofirm_scaling_and_ensemble")]
    public async Task MelodyPowersAndScalingCards_MatchSource(string scenario)
    {
        var run = new RunState($"fool-g3-powers-{scenario}", new Overgrowth());
        Player player = Player.CreateForNewRun(ModelDb.Character<Silent>(), run);
        run.AddPlayer(player);

        int dummyCount = scenario == "lullaby_kiverse_songpath_violentchord_motif" ? 2 : 1;
        var room = new CombatRoom(() => Enumerable.Range(0, dummyCount)
            .Select(_ => (MonsterModel)ModelDb.Monster<TrainingDummy>().MutableClone())
            .ToArray());
        await room.Enter(run);
        CombatState state = room.Engine.State;
        foreach (Creature e in state.Enemies)
        {
            e.SetMaxHpInternal(400);
            e.SetCurrentHpInternal(400);
        }
        Creature enemy = state.Enemies[0];
        PlayerCombatState pcs = player.PlayerCombatState!;
        pcs.Energy = 30;

        switch (scenario)
        {
            case "lullaby_kiverse_songpath_violentchord_motif":
                AddToPile<DefendFool>(player, PileType.Draw);
                AddToPile<DefendFool>(player, PileType.Draw);
                AddToPile<DefendFool>(player, PileType.Draw);
                await room.Engine.PlayCardAsync(player, AddToPile<Lullaby>(player, PileType.Hand), null);
                await room.Engine.PlayCardAsync(player, AddToPile<SongPath>(player, PileType.Hand), null);
                ViolentChord vcCard = AddToPile<ViolentChord>(player, PileType.Hand);
                Assert.Equal(0, vcCard.EnergyCost);
                await room.Engine.PlayCardAsync(player, vcCard, null);
                await room.Engine.PlayCardAsync(player, AddToPile<Motif>(player, PileType.Hand), null);

                // v0.115.0 ViolentChord: first Wah consumes CombatTargets RNG and deals 7 Unpowered damage to 1 random enemy.
                int targetsCounterBefore = run.Rng.CombatTargets.Counter;
                int enemy1Before = state.Enemies[0].CurrentHp;
                int enemy2Before = state.Enemies[1].CurrentHp;
                await room.Engine.PlayCardAsync(player, AddToPile<WahTouch>(player, PileType.Hand), enemy);
                Assert.Equal(targetsCounterBefore + 1, run.Rng.CombatTargets.Counter);
                int e1Loss = enemy1Before - state.Enemies[0].CurrentHp;
                int e2Loss = enemy2Before - state.Enemies[1].CurrentHp;
                // WahTouch deals 6 to enemy[0]; ViolentChord adds 7 to either enemy[0] or enemy[1].
                Assert.Equal(6 + 7, e1Loss + e2Loss);
                Assert.True((e1Loss == 13 && e2Loss == 0) || (e1Loss == 6 && e2Loss == 7));

                // KiVerse doubles next melody card play count (ChoKi gives 8 Block twice + SongPath 4 + Lullaby 16!).
                await room.Engine.PlayCardAsync(player, AddToPile<KiVerse>(player, PileType.Hand), null);
                int blockBefore = player.Creature.Block;
                await room.Engine.PlayCardAsync(player, AddToPile<ChoKi>(player, PileType.Hand), null);
                // ChoKi (Cho counts for KiVerse) replays twice (8+8=16 Block) + SongPath (4) + Lullaby (v0.115.0: 16).
                Assert.Equal(16 + 4 + 16, player.Creature.Block - blockBefore);
                Assert.Empty(player.Creature.Powers.OfType<KiVersePower>());

                // v0.115.0 SteadyCadence LoseAll resets melodies so a second completion in the SAME turn pays LullabyPower (+16) again!
                await room.Engine.PlayCardAsync(player, AddToPile<SteadyCadence>(player, PileType.Hand), null);
                int blockBeforeSecondCompletion = player.Creature.Block;
                await room.Engine.PlayCardAsync(player, AddToPile<WahChoKi>(player, PileType.Hand), enemy);
                // WahChoKi (8 Block) + SongPath (4) + Lullaby second completion (16) = 28.
                Assert.Equal(8 + 4 + 16, player.Creature.Block - blockBeforeSecondCompletion);

                // v0.114.0 KiVerse does not replay Ki-only cards; v0.115.0 KiVersePower persists across turn end!
                await room.Engine.PlayCardAsync(player, AddToPile<KiVerse>(player, PileType.Hand), null);
                await room.Engine.PlayCardAsync(player, AddToPile<KiWhip>(player, PileType.Hand), enemy);
                Assert.Equal(1, player.Creature.GetPower<KiVersePower>()?.Amount ?? 0);
                for (int i = 0; i < 6; i++)
                    AddToPile<DefendFool>(player, PileType.Draw);
                await room.Engine.EndPlayerTurnAsync();
                Assert.Equal(1, player.Creature.GetPower<KiVersePower>()?.Amount ?? 0);

                // Regression (#1157 review): turn-end autoplays (DarkEmbrace + Hellraiser after CardPlaysStartedThisTurn
                // resets to 0) must not collide with earlier PlayOrdinals in the same TurnKey and falsely trigger Lullaby.
                foreach (PowerModel p in player.Creature.Powers.ToList())
                    await PowerCmd.Remove(p);
                foreach (CardModel c in pcs.Hand.Cards.ToList())
                    CardPileCmd.Remove(c);
                foreach (CardModel c in pcs.DrawPile.Cards.ToList())
                    CardPileCmd.Remove(c);
                foreach (CardModel c in pcs.DiscardPile.Cards.ToList())
                    CardPileCmd.Remove(c);
                pcs.Energy = 20;
                player.Creature.LoseBlockInternal(player.Creature.Block);
                foreach (Creature e in state.Enemies)
                {
                    foreach (PowerModel ep in e.Powers.ToList())
                        await PowerCmd.Remove(ep);
                    e.SetMaxHpInternal(400);
                    e.SetCurrentHpInternal(400);
                }
                // Play WahChoKi (ordinal 1) -> SteadyCadence (ordinal 2, LoseAll clears all 3 melodies) -> Lullaby (after clear).
                await room.Engine.PlayCardAsync(player, AddToPile<WahChoKi>(player, PileType.Hand), enemy);
                await room.Engine.PlayCardAsync(player, AddToPile<SteadyCadence>(player, PileType.Hand), null);
                Assert.Equal(0, MelodyCmd.MelodyCount(player));
                await room.Engine.PlayCardAsync(player, AddToPile<Lullaby>(player, PileType.Hand), null);
                await PowerCmd.Apply<DarkEmbracePower>(state, player.Creature, 2m, player.Creature, null);
                await PowerCmd.Apply<HellraiserPower>(state, player.Creature, 1m, player.Creature, null);
                player.Creature.LoseBlockInternal(player.Creature.Block);
                // Put 1 Ethereal card in Hand and 2 StrikeFools on top of DrawPile (above 5 DefendFools for next hand).
                for (int i = 0; i < 5; i++)
                    AddToPile<DefendFool>(player, PileType.Draw, CardPilePosition.Bottom);
                AddToPile<StrikeFool>(player, PileType.Draw, CardPilePosition.Top);
                AddToPile<StrikeFool>(player, PileType.Draw, CardPilePosition.Top);
                AddToPile<Dazed>(player, PileType.Hand);

                CombatState cloneBeforeTurnEnd = state.Clone();
                int cloneHpBefore = cloneBeforeTurnEnd.Players[0].Creature.CurrentHp;
                int cloneEnemyHpBefore = cloneBeforeTurnEnd.Enemies.Sum(e => e.CurrentHp);
                await cloneBeforeTurnEnd.Engine!.EndPlayerTurnAsync();
                Assert.Equal(12, cloneEnemyHpBefore - cloneBeforeTurnEnd.Enemies.Sum(e => e.CurrentHp));
                Assert.Equal(16, cloneHpBefore - cloneBeforeTurnEnd.Players[0].Creature.CurrentHp);

                int hpBeforeTurnEnd = player.Creature.CurrentHp;
                int enemyHpBeforeTurnEnd = state.Enemies.Sum(e => e.CurrentHp);
                await room.Engine.EndPlayerTurnAsync();
                Assert.Equal(12, enemyHpBeforeTurnEnd - state.Enemies.Sum(e => e.CurrentHp));
                // 2 TrainingDummies attack for 8 each = 16; 0 Lullaby block means full 16 HP lost.
                Assert.Equal(16, hpBeforeTurnEnd - player.Creature.CurrentHp);
                break;

            case "chobarbs_chokichorus_chofirm_scaling_and_ensemble":
                // ChoBarbs grants Block + TemporaryThornsPower -> ThornsPower until enemy turn end.
                await room.Engine.PlayCardAsync(player, AddToPile<ChoBarbs>(player, PileType.Hand), null);
                Assert.Equal(8, player.Creature.Block);
                Assert.Equal(2, player.Creature.GetPower<ThornsPower>()?.Amount ?? 0);

                // ChoFirm doubles block when player has an arrow.
                pcs.GainArrow();
                int blockBeforeFirm = player.Creature.Block;
                await room.Engine.PlayCardAsync(player, AddToPile<ChoFirm>(player, PileType.Hand), null);
                Assert.Equal(10, player.Creature.Block - blockBeforeFirm);

                // v0.115.0 ChoChorus: 2-cost, 10 Block, auto-plays WahCho (3 Block + 3 Damage) + KiWhip (5 Damage).
                WahCho handWahCho = AddToPile<WahCho>(player, PileType.Hand);
                AddToPile<KiWhip>(player, PileType.Hand);
                ChoChorus chorus = AddToPile<ChoChorus>(player, PileType.Hand);
                Assert.Equal(2, chorus.EnergyCost);
                int enemyBeforeChorus = enemy.CurrentHp;
                int blockBeforeChorus = player.Creature.Block;
                await room.Engine.PlayCardAsync(player, chorus, null);
                Assert.Equal(8, enemyBeforeChorus - enemy.CurrentHp);
                Assert.Equal(10 + 3, player.Creature.Block - blockBeforeChorus);

                // v0.114.0 WahSymphony scales with Cho/Ki cards only (ChoBarbs, ChoFirm, WahCho, KiWhip, ChoChorus = 5 -> 6 + 4*5 = 26).
                WahSymphony symphony = AddToPile<WahSymphony>(player, PileType.Hand);
                int choKiCardCount = pcs.AllPiles
                    .SelectMany(p => p.Cards)
                    .Count(c => c.Tags.Contains(CardTag.Cho) || c.Tags.Contains(CardTag.Ki));
                Assert.Equal(5, choKiCardCount);
                int hpBeforeSym = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, symphony, null);
                Assert.Equal(26, hpBeforeSym - enemy.CurrentHp);

                int hpBeforeRhythm = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, AddToPile<RhythmStrike>(player, PileType.Hand), enemy);
                // 3 melodies played (Wah, Cho, Ki) -> 1 + 3 = 4 hits * 4 = 16 damage.
                Assert.Equal(16, hpBeforeRhythm - enemy.CurrentHp);

                // v0.115.0 HarmonicShield: gains 5 Block (1 + MelodyCount = 4) separate times -> with 1 Dexterity = (5+1)*4 = 24!
                await PowerCmd.Apply<DexterityPower>(state, player.Creature, 1m, player.Creature, null);
                int blockBeforeHarm = player.Creature.Block;
                await room.Engine.PlayCardAsync(player, AddToPile<HarmonicShield>(player, PileType.Hand), null);
                Assert.Equal(24, player.Creature.Block - blockBeforeHarm);

                // WahHammer glows gold and doubles damage against impaled enemy.
                WahHammer wahHammer = AddToPile<WahHammer>(player, PileType.Hand);
                Assert.False(wahHammer.ShouldGlowGold);
                pcs.GainArrow();
                await room.Engine.PlayCardAsync(player, AddToPile<FoolishShot>(player, PileType.Hand), enemy);
                Assert.True(wahHammer.ShouldGlowGold);
                int hpBeforeHammer = enemy.CurrentHp;
                await room.Engine.PlayCardAsync(player, wahHammer, enemy);
                Assert.Equal(18, hpBeforeHammer - enemy.CurrentHp);

                Assert.True(ModelDb.Card<Ensemble>().IsMultiplayerOnly);

                for (int i = 0; i < 6; i++)
                    AddToPile<DefendFool>(player, PileType.Draw);
                await room.Engine.EndPlayerTurnAsync();
                Assert.Equal(0, player.Creature.GetPower<ThornsPower>()?.Amount ?? 0);
                break;
        }
    }

    private static T AddToPile<T>(Player player, PileType pile, CardPilePosition position = CardPilePosition.Bottom)
        where T : CardModel
    {
        var card = (T)ModelDb.Card<T>().MutableClone();
        card.AssignOwner(player);
        CardPileCmd.Add(card, pile, position);
        return card;
    }

    private sealed class SpecificCardSelector(CardModel chosen) : ICardSelectionDecisionSource
    {
        public Task<IReadOnlyList<CardModel>> ChooseCardsAsync(CardSelectionRequest request) =>
            Task.FromResult<IReadOnlyList<CardModel>>(
                request.Candidates.Contains(chosen) ? [chosen] : request.Candidates.Take(request.MinCount).ToArray());
    }

    private sealed class FirstPlayCapturePower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;
        public List<(CardModel Card, bool IsFirst)> Captured { get; } = [];

        public override Task AfterCardPlayed(CardPlay cardPlay)
        {
            Captured.Add((cardPlay.Card, MelodyCmd.IsFirstPlayOfMelody(cardPlay, CardTag.Wah)));
            return Task.CompletedTask;
        }
    }
}

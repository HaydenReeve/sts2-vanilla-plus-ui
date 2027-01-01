using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Afflictions;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

using Byrdpip = MegaCrit.Sts2.Core.Models.Monsters.Byrdpip;
using CardPlay = MegaCrit.Sts2.Core.Entities.Cards.CardPlay;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds beside another mod that patches the game's methods.
/// </summary>
public sealed class PatchTests : IDisposable
{
    public void Dispose()
    {
        OtherMod.Answer = null;
        OtherMod.Changes = "";
        OtherMod.Chosen = null;
        OtherMod.HasReduced = false;
    }

    /// <summary>
    ///     The other mod's patches on hits, attacks, and this card only keep count, or have nothing to do.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad))]
    [InlineData(typeof(DefendIronclad))]
    [InlineData(typeof(IronWave))]
    [InlineData(typeof(ShrugItOff))]
    [InlineData(typeof(Thunderclap))]
    public void AHarmlessPatchLeavesThePreview(Type type)
    {
        using Fight fight = new(2);
        CardModel card = fight.Add(PileType.Hand, type);
        int before = OtherMod.Hits;

        Comparison comparison = fight.Play(card, fight.TargetFor(card));

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
        Assert.True(OtherMod.Hits > before);
    }

    [GameTheory]
    [InlineData(typeof(DefendIronclad), "block")]
    [InlineData(typeof(DefendIronclad), "again")]
    [InlineData(typeof(ShrugItOff), "hand")]
    [InlineData(typeof(StrikeIronclad), "weak")]
    [InlineData(typeof(StrikeIronclad), "attack")]
    [InlineData(typeof(StrikeIronclad), "damage")]
    [InlineData(typeof(Neutralize), "powers")]
    [InlineData(typeof(TwinStrike), "")]
    public void ACardThatAPatchChangesHasNoPreview(Type type, string changes)
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, type);
        OtherMod.Changes = changes;

        Assert.NotNull(fight.Play(card, fight.TargetFor(card)).Refused);
    }

    /// <summary>
    ///     The other mod does more as Vital Spark grows or goes away, and a card does neither. Inflame gives
    ///     another power, and a tainted Defend has Vital Spark make each hit on you worse.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), false)]
    [InlineData(typeof(Inflame), false)]
    [InlineData(typeof(DefendIronclad), true)]
    public void APatchOnAnotherHookOfAPowerLeavesThePreview(Type type, bool isTainted)
    {
        using Fight fight = new(2);
        fight.Give<VitalSparkPower>(fight.Enemies[1], 3);
        CardModel card = fight.Add(PileType.Hand, type);
        if (isTainted)
            card.AfflictInternal(ModelDb.Affliction<Tainted>().ToMutable(), 3);

        OtherMod.Changes = "spark";

        Comparison comparison = fight.Play(card, fight.TargetFor(card));

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     The other mod heals as a power for a time ends, in the code that each such power inherits. Or it
    ///     changes what <see cref="ArtifactPower"/> answers, which the forecast asks the power itself.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(FlexPotionPower), "lent")]
    [InlineData(typeof(ArtifactPower), "artifact")]
    public void APatchThatNobodyElseAsksAboutLeavesTheMark(Type power, string changes)
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, 40, 80);
        fight.Give(fight.You, power, 5);
        OtherMod.Changes = changes;

        Comparison comparison = fight.Play();

        Assert.NotEmpty(comparison.Unread);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     The other mod keeps the listeners from a card with its own keyword.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyACardWithTheModsKeywordHasNoPreview(bool isQuiet)
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        if (isQuiet)
            card.AddKeyword(OtherMod.Quiet);

        (fight.Play(card, fight.Enemies[0]).Refused is not null).ShouldBe(isQuiet);
    }

    /// <summary>
    ///     The other mod marks this one card as its play begins, and only then does something at its end.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Anger), true)]
    [InlineData(typeof(StrikeIronclad), false)]
    public void AMarkMadeAsThePlayBeginsCountsAtItsEnd(Type type, bool isMarked)
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, type);

        (fight.Play(card, fight.Enemies[0]).Refused is not null).ShouldBe(isMarked);
    }

    /// <summary>
    ///     The other mod may change how much Plating an enemy is given in a co-op fight, which the game
    ///     never asks about Plating that the enemy has.
    /// </summary>
    [GameFact]
    public void HeldPlatingIsFreeOfAPatchOnGivingIt()
    {
        using Fight fight = new(playerCount: 2);
        fight.Give<PlatingPower>(fight.Enemies[0], 9).EndTurn();

        Comparison comparison = fight.Play();

        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     An enemy that is given Plating in the round is in doubt, and nobody else.
    /// </summary>
    [GameFact]
    public void PlatingThatAnEnemyIsGivenIsInDoubt()
    {
        using Fight fight = new(2, playerCount: 2);
        StepReader gives = new(
            RoundStep.EnemyTurnStart,
            CreatureMap.IdOf(fight.Enemies[0]),
            [new ChangePower(CreatureMap.IdOf(fight.Enemies[0]), PowerKeys.Of<PlatingPower>(), 5)]
        );

        ForecastResult forecast = fight.Forecast(gives)!;

        forecast
            .Creatures.SelectMany(c => c.Value.NotPreviewed.Select(source => (c.Key, source)))
            .ShouldBe([(CreatureMap.IdOf(fight.Enemies[0]), nameof(PowerCmd.Apply))]);
    }

    /// <summary>
    ///     A patch takes over each hit on a player with a pet of its own, and another goes by whom that hit
    ///     was on. The enemy's powers hit it in no such call. The patch may treat you in its own way too
    ///     when you have a pet.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHitIsSureBesideAPatchForAnotherPlayersPet(bool hasOsty)
    {
        using Fight fight = new(playerCount: 2);
        if (hasOsty)
            fight.SummonOsty(6);

        Creature other = fight.Others.Single();
        fight.AddPet<BigDummy>(20, other);
        fight.Give<PoisonPower>(fight.Enemies[0], 5);
        fight.Give<ModdedPowerTests.RecoilPower>(fight.Enemies[0], 4);
        OtherMod.Changes = "guard";

        ForecastResult forecast = fight.Forecast()!;

        fight.EndTurn();
        InDoubt(fight, forecast).ShouldBe(hasOsty ? [fight.You, other] : [other]);
        forecast.For(CreatureMap.IdOf(fight.You)).Outcomes.Single().Hp.ShouldBe(fight.You.CurrentHp);
        forecast.For(CreatureMap.IdOf(fight.Enemies[0])).Outcomes.Single().Hp.ShouldBe(fight.Enemies[0].CurrentHp);
    }

    /// <summary>
    ///     Thorns hits the enemy from inside the hit that the patch takes over.
    /// </summary>
    [GameFact]
    public void AHitThatAnswersAnotherIsInDoubtWithIt()
    {
        using Fight fight = new();
        fight.AddPet<BigDummy>(20);
        fight.Give<ThornsPower>(fight.You, 3);
        OtherMod.Changes = "guard";

        InDoubt(fight, fight.Forecast()!).ShouldContain(fight.Enemies[0]);
    }

    /// <summary>
    ///     A patch halves a heal that happens inside another patched call, and only for whom has the relic
    ///     does that call say so.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHealIsOnlyInDoubtWhereAPatchAroundItSaysSo(bool isHalved)
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, 30, 80);
        fight.Give<RegenPower>(fight.You, 4);
        if (isHalved)
            fight.GiveRelic(typeof(TouchOfOrobas));

        OtherMod.Changes = "half";
        ForecastResult forecast = fight.Forecast()!;

        fight.EndTurn();
        InDoubt(fight, forecast).Contains(fight.You).ShouldBe(isHalved);
        if (!isHalved)
            forecast.For(CreatureMap.IdOf(fight.You)).Outcomes.Single().Hp.ShouldBe(fight.You.CurrentHp);
    }

    /// <summary>
    ///     The enemy lies at 0 HP, and its next move heals it while a patch on heals has nothing to do.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(TestSubjectBoss))]
    [InlineData(typeof(DecimillipedeElite))]
    public void AnEnemyThatComesBackHasItsNumberAndItsMove(Type encounter)
    {
        using Fight fight = new(encounter);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(fight.You, 999, 999);
        Fight.SetHp(enemy, 1, 40);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), enemy);
        for (int round = 0; round < 3 && !enemy.Monster!.NextMove.Intents.Any(i => i is HealIntent); round++)
            _ = fight.EndTurn();

        enemy.CurrentHp.ShouldBe(0);
        CreatureForecast forecast = fight.Forecast()!.For(CreatureMap.IdOf(enemy));

        _ = fight.EndTurn();
        enemy.CurrentHp.ShouldBeGreaterThan(0);
        forecast.NotPreviewed.ShouldBeEmpty();
        forecast.Outcomes.Single().Hp.ShouldBe(enemy.CurrentHp);
        forecast.NeverActs.ShouldBeFalse();
    }

    private static IEnumerable<Creature> InDoubt(Fight fight, ForecastResult forecast)
    {
        return fight
            .Enemies.Concat(fight.Others)
            .Prepend(fight.You)
            .Where(c => forecast.For(CreatureMap.IdOf(c)).NotPreviewed.Count > 0);
    }

    private sealed class StepReader(RoundStep at, CreatureId who, IReadOnlyList<ForecastEffect> effects) : IEffectReader
    {
        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            return step == at && actor == who ? effects : [];
        }
    }

    [GameTheory]
    [InlineData("attack", "MONSTER.MOCK_ATTACK_MONSTER")]
    [InlineData("damage", "Damage")]
    [InlineData("turn", "MONSTER.MOCK_ATTACK_MONSTER")]
    [InlineData("repeat", "MONSTER.MOCK_ATTACK_MONSTER")]
    [InlineData("listeners", "StartTurn")]
    [InlineData("list", "MONSTER.MOCK_ATTACK_MONSTER")]
    public void ANumberIsInDoubtWhenAPatchChangesTheEnemiesTurn(string changes, string source)
    {
        using Fight fight = new();
        OtherMod.Changes = changes;

        Assert.Equal([source], fight.Play().Unread);
    }

    /// <summary>
    ///     Poison stuns the eel before it acts, and the patch is around that move as well.
    /// </summary>
    [GameFact]
    public void AMoveThatTookAnothersPlaceIsInDoubtBesideAPatchOnTheTurn()
    {
        using Fight fight = new(typeof(TerrorEelElite));
        Fight.SetHp(fight.Enemies[0], 74, 140);
        fight.Give<PoisonPower>(fight.Enemies[0], 5);
        OtherMod.Changes = "turn";

        fight.Play().Unread.ShouldBe([fight.Enemies[0].ModelId.ToString()]);
    }

    /// <summary>
    ///     The patch moves the damage that gets past Osty from you to your other pet, which the forecast
    ///     never hits. It does nothing for the other player, whose pet is of another kind.
    /// </summary>
    [GameFact]
    public void APatchOnAHitLeavesEachPetOfThePlayerInDoubt()
    {
        using Fight fight = new(playerCount: 2);
        fight.SummonOsty(6);
        Creature next = fight.AddPet<BigDummy>(20);
        _ = fight.AddPet<Byrdpip>(20, fight.Others.Single());
        OtherMod.Changes = "pets";

        ForecastResult forecast = fight.Forecast()!;

        fight.EndTurn();
        next.CurrentHp.ShouldBe(16);
        forecast
            .Creatures.Where(c => c.Value.NotPreviewed.Count > 0)
            .Select(c => c.Key)
            .ShouldBe(new[] { fight.You, fight.Me.Osty!, next }.Select(CreatureMap.IdOf), true);
    }

    /// <summary>
    ///     The game's hook has no list of modifiers to give beside a patch that asks for every argument,
    ///     which the game itself can't play on with. The receipt still says what Vulnerable adds.
    /// </summary>
    [GameFact]
    public void APatchThatAsksForEveryArgumentLeavesTheReceipt()
    {
        using Fight fight = new();
        fight.Give<VulnerablePower>(fight.You, 2);
        Harmony harmony = new("VanillaPlusUI.GameCode.Tests.Arguments");
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.ModifyDamage)),
            postfix: new HarmonyMethod(typeof(PatchTests), nameof(AskForAll))
        );

        try
        {
            fight.Forecast()!
                .Receipts[CreatureMap.IdOf(fight.You)]
                .Lines.SelectMany(l => l.Modifiers)
                .ShouldBe([new Modifier("POWER.VULNERABLE_POWER", 5)]);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void AskForAll(object[] __args) { }

    /// <summary>
    ///     The Nibbit slices in the second round, which also gives it block.
    /// </summary>
    [GameFact]
    public void AMoveThatAPatchMayChangeStillCountsAsItIs()
    {
        using Fight fight = new(typeof(NibbitsWeak));
        fight.EndTurn();
        CreatureId nibbit = CreatureMap.IdOf(fight.Enemies[0]);
        int block = fight.Forecast()!.Outcomes.Single().Ledger[nibbit].Block;
        OtherMod.Changes = "turn";

        ForecastResult result = fight.Forecast()!;

        block.ShouldBeGreaterThan(0);
        result.For(nibbit).NotPreviewed.ShouldBe(["MONSTER.NIBBIT"]);
        result.Outcomes.Single().Ledger[nibbit].Block.ShouldBe(block);
    }

    /// <summary>
    ///     The patch only follows up on a heal for someone who is alive.
    /// </summary>
    [GameFact]
    public void APatchThatLeavesARevivalAloneLeavesTheNumber()
    {
        using Fight fight = new(damage: 15);
        Fight.SetHp(fight.You, 10, 80);
        fight.GiveRelic(typeof(LizardTail));
        OtherMod.Changes = "heal";

        fight.AssertRight(40);
    }

    /// <summary>
    ///     The patch on Regen gives block, which only helps the holder's own side.
    /// </summary>
    [GameTheory]
    [InlineData("regen", true)]
    [InlineData("", false)]
    public void APatchThatOnlyHelpsLeavesTheOtherSideFree(string changes, bool isInDoubt)
    {
        using Fight fight = new(2, playerCount: 2);
        fight.Give<RegenPower>(fight.You, 3);
        OtherMod.Changes = changes;

        ForecastResult result = fight.Forecast()!;

        result.For(CreatureMap.IdOf(fight.You)).NotPreviewed.Any().ShouldBe(isInDoubt);
        fight.Enemies.ShouldAllBe(e => result.For(CreatureMap.IdOf(e)).NotPreviewed.Count == 0);
    }

    [GameFact]
    public void OnlyTheCreatureThatAPatchPicksIsInDoubt()
    {
        using Fight fight = new(2);
        fight.Give<PlatingPower>(fight.Enemies[0], 3).Give<PlatingPower>(fight.Enemies[1], 3);
        OtherMod.Chosen = fight.Enemies[1];

        ForecastResult result = fight.Forecast()!;

        Assert.Empty(result.For(CreatureMap.IdOf(fight.You)).NotPreviewed);
        Assert.Empty(result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed);
        Assert.Equal(["GainBlock"], result.For(CreatureMap.IdOf(fight.Enemies[1])).NotPreviewed);
    }

    /// <summary>
    ///     Block of an unknown amount only matters once something hits the enemy, but a patch can turn it
    ///     into anything.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnemyWhoseBlockAPatchChangesIsMarked(bool isChosen)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        MoveState move = new(
            "DEFEND",
            async _ => await CreatureCmd.GainBlock(enemy, 5m, ValueProp.Move, null),
            new DefendIntent()
        ) { FollowUpStateId = enemy.Monster!.NextMove.Id };
        enemy.Monster.SetMoveImmediate(move);
        OtherMod.Chosen = isChosen ? enemy : null;

        Assert.Equal(isChosen ? ["GainBlock"] : [], fight.Play().Unread);
    }

    /// <summary>
    ///     The patch on one of the power's hooks writes down what the patch on another acts on.
    /// </summary>
    [GameTheory]
    [InlineData("")]
    [InlineData("slippery")]
    public void PatchesOnTheHooksOfOneModelAreReadTogether(string changes)
    {
        using Fight fight = new();
        fight.Give<SlipperyPower>(fight.You, 2);
        OtherMod.Changes = changes;

        Assert.Equal(changes == "" ? [] : ["POWER.SLIPPERY_POWER"], fight.Play().Unread);
    }

    /// <summary>
    ///     The patch only does something for each orb while it is on. A player's orbs reach the enemies as
    ///     well.
    /// </summary>
    [GameTheory]
    [InlineData(1, false, "orbs", false)]
    [InlineData(2, false, "orbs", false)]
    [InlineData(1, true, "orbs", true)]
    [InlineData(2, true, "orbs", true)]
    [InlineData(2, true, "", false)]
    public void APatchOnOrbsLooksAtTheOrbsThere(int players, bool hasOrbs, string changes, bool isMarked)
    {
        using Fight fight = new(playerCount: players);
        OtherMod.Changes = changes;
        foreach (Creature player in hasOrbs ? fight.Others.Prepend(fight.You) : [])
            fight.AddOrb(typeof(FrostOrb), 1, player.Player);

        ForecastResult result = fight.Forecast()!;

        Assert.Equal(isMarked, result.For(CreatureMap.IdOf(fight.You)).NotPreviewed.Count > 0);
        Assert.Equal(isMarked, result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.Count > 0);
    }

    /// <summary>
    ///     The other mod decides during the fight, and writes that down in a field of its own.
    /// </summary>
    [GameFact]
    public void AModThatStartsToChangeTheFightIsSeenAtOnce()
    {
        using Fight fight = new();
        CreatureId you = CreatureMap.IdOf(fight.You);
        fight.Forecast()!.For(you).NotPreviewed.ShouldBeEmpty();

        OtherMod.Changes = "attack";
        fight.Forecast()!.For(you).NotPreviewed.ShouldNotBeEmpty();

        OtherMod.Changes = "";
        fight.Forecast()!.For(you).NotPreviewed.ShouldBeEmpty();
    }

    [GameFact]
    public void APatchMadeAfterAFightIsSeenInTheNext()
    {
        Harmony late = new("late");
        using (Fight fight = new())
            Assert.Empty(fight.Play().Unread);

        try
        {
            late.CreateClassProcessor(typeof(OtherMod.Late)).Patch();
            using Fight next = new();
            Assert.Equal(["MONSTER.MOCK_ATTACK_MONSTER"], next.Play().Unread);
        }
        finally
        {
            late.UnpatchAll("late");
        }
    }

    /// <summary>
    ///     A list of all there is belongs to nobody, and is asked for with nothing.
    /// </summary>
    [GameFact]
    public void APatchOnAMethodThatTakesNothingCanBeAskedAbout()
    {
        using Fight fight = new();
        OtherMod.Changes = "characters";
        CodeTracer tracer = new(new AnyMoment(fight.You, null, null));

        tracer
            .IsChanged(AccessTools.PropertyGetter(typeof(ModelDb), nameof(ModelDb.AllCharacters)), [], Trace.Empty)
            .ShouldBeTrue();
    }

    [GameFact]
    public void ARelicWhoseCodeIsPatchedIsMarked()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(FakeOrichalcum));

        Assert.Equal(["RELIC.FAKE_ORICHALCUM"], fight.Play().Unread);
    }

    [GameFact]
    public void ARelicThatDoesNothingInARoundIsNotMarked()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(TouchOfOrobas));

        Assert.Empty(fight.Play().Unread);
    }

    /// <summary>
    ///     A mod can leave a place for another to answer in its stead, which may come along later.
    /// </summary>
    [GameFact]
    public void AQuestionActsOnTheGameOnlyOnceSomeoneAnswersIt()
    {
        MethodInfo asking = typeof(OtherMod).GetMethod(nameof(OtherMod.IsReady))!;

        StartFight();
        OtherMods.NotesOf(asking).ShouldNotBeNull();

        OtherMod.Answer = () => true;
        StartFight();
        OtherMods.NotesOf(asking).ShouldBeNull();

        return;

        static void StartFight()
        {
            using Fight fight = new();
            OtherMods.LookAgain(fight.You.CombatState!);
        }
    }
}

// Harmony finds these by their names.
// ReSharper disable UnusedMember.Local
/// <summary>
///     Stands for another mod. Its patches change the fight only while <see cref="Changes"/> says so.
/// </summary>
internal static class OtherMod
{
    /// <summary>What answers for <see cref="IsReady"/>.</summary>
    public static Func<bool>? Answer;

    /// <summary>A keyword that the mod adds as it loads.</summary>
    public static CardKeyword Quiet;

    private static int gone;

    public static string Changes { get; set; } = "";
    public static int Hits { get; private set; }

    /// <summary>The creature that gains more block.</summary>
    public static Creature? Chosen { get; set; }

    /// <summary>
    ///     Whether Slippery has reduced a hit since the last test.
    /// </summary>
    public static bool HasReduced { get; set; }

    /// <summary>What the next Strength turns into, if anything.</summary>
    public static PowerModel? Spare { get; set; }

    public static bool HasBegun(CardPlay play)
    {
        return Remembers.HasBegun(play);
    }

    public static bool IsReady()
    {
        return Answer?.Invoke() ?? true;
    }

    public static void Load(Harmony harmony)
    {
        Quiet = (CardKeyword)4_711;

        foreach (Type patch in new[]
                 {
                     typeof(Defend), typeof(Strike), typeof(MoreHits), typeof(Wave), typeof(CountHits),
                     typeof(Attacks), typeof(Losses), typeof(Turns), typeof(Amounts), typeof(FreeBlock),
                     typeof(Repeats), typeof(Listeners), typeof(Lists), typeof(Blocks), typeof(Reduces),
                     typeof(Consumes), typeof(Hands), typeof(Orbs), typeof(Characters), typeof(Upgrades),
                     typeof(Confirms), typeof(Quiets), typeof(Marks), typeof(Echoes),
                     typeof(Scales), typeof(Hushes), typeof(Remembers), typeof(Again), typeof(Hold),
                     typeof(Heals), typeof(Grows), typeof(Swaps), typeof(Weighs), typeof(Guards), typeof(Spares),
                     typeof(Halves), typeof(HalvesRegen), typeof(IsExactFor),
                     typeof(SparkGrows), typeof(SparkEnds), typeof(LentEnds), typeof(Lets),
                 })
            harmony.CreateClassProcessor(patch).Patch();
    }

    private static void Count()
    {
        Hits++;
    }

    [HarmonyPatch(typeof(DefendIronclad), "OnPlay")]
    private static class Defend
    {
        private static bool Prefix(DefendIronclad __instance, CardPlay cardPlay, ref Task __result)
        {
            if (Changes != "block")
                return true;

            __result = CreatureCmd.GainBlock(__instance.Owner.Creature, 9m, ValueProp.Move, cardPlay);
            return false;
        }
    }

    [HarmonyPatch(typeof(StrikeIronclad), "OnPlay")]
    private static class Strike
    {
        private static void Postfix(PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
        {
            if (Changes == "weak")
                __result = Weaken(__result, choiceContext, cardPlay.Target!);
        }

        private static async Task Weaken(Task before, PlayerChoiceContext context, Creature target)
        {
            await before;
            await PowerCmd.Apply<WeakPower>(context, target, 1, null, null);
        }
    }

    /// <summary>
    ///     Changes what a relic does only as a player gets it.
    /// </summary>
    [HarmonyPatch(typeof(TouchOfOrobas), nameof(TouchOfOrobas.GetUpgradedStarterRelic))]
    private static class Upgrades
    {
        private static bool Prefix(RelicModel starterRelic, out RelicModel __result)
        {
            __result = starterRelic;
            return false;
        }
    }

    [HarmonyPatch(typeof(TwinStrike), "OnPlay", MethodType.Async)]
    private static class MoreHits
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            foreach (CodeInstruction instruction in code)
            {
                yield return instruction;

                if (instruction.operand is MethodInfo
                    {
                        Name: nameof(AttackCommand.WithHitCount),
                    })
                {
                    yield return new CodeInstruction(OpCodes.Ldc_I4_3);
                    yield return new CodeInstruction(OpCodes.Callvirt, instruction.operand);
                }
            }
        }
    }

    /// <summary>
    ///     Adds to the most cards that a hand can hold, which it only does while it says so.
    /// </summary>
    [HarmonyPatch(typeof(CardPileCmd), "DrawInternal", MethodType.Async)]
    private static class Hold
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase __originalMethod)
        {
            FieldInfo player = __originalMethod.DeclaringType!.GetField("player")!;

            foreach (CodeInstruction instruction in code)
            {
                yield return instruction;

                if (instruction.operand is not MethodInfo { Name: "get_MaxCardsInHand" })
                    continue;

                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, player);
                yield return new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Player), nameof(Player.Creature)));
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Hold), nameof(Most)));
            }
        }

        private static int Most(int usual, Creature creature)
        {
            return usual + (Changes == "hand" && creature.IsPlayer ? 2 : 0);
        }
    }

    [HarmonyPatch(typeof(CardModel), "GeneratePlayCount")]
    private static class Again
    {
        private static async Task<int> Postfix(Task<int> __result)
        {
            int count = await __result;
            return Changes == "again" ? count + 1 : count;
        }
    }

    [HarmonyPatch(typeof(IronWave), "OnPlay", MethodType.Async)]
    private static class Wave
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            return code.Prepend(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(OtherMod), nameof(Count))));
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.DamageBlockInternal))]
    private static class CountHits
    {
        private static void Prefix(Creature __instance, out int __state)
        {
            __state = __instance.CurrentHp;
        }

        private static void Postfix(int __state)
        {
            if (__state >= 0)
                Count();
        }
    }

    [HarmonyPatch(typeof(AttackCommand), nameof(AttackCommand.Execute))]
    private static class Attacks
    {
        private static bool Prefix(AttackCommand __instance, ref Task<AttackCommand> __result)
        {
            if (Changes != "attack")
                return true;

            __result = Task.FromResult(__instance);
            return false;
        }

        private static void Postfix(ref Task<AttackCommand> __result)
        {
            __result = Watch(__result);
        }

        private static async Task<AttackCommand> Watch(Task<AttackCommand> attack)
        {
            AttackCommand done = await attack;
            Count();
            return done;
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.LoseHpInternal))]
    private static class Losses
    {
        private static void Prefix(Creature __instance, ref decimal amount, bool dryRun)
        {
            if (Changes == "damage")
                amount *= 2;

            if (Changes == "pets" && !dryRun && __instance.Pets.LastOrDefault(p => p.IsAlive && p.Monster is BigDummy) is { } next)
            {
                next.LoseHpInternal(amount);
                amount = 0;
            }
        }
    }

    /// <summary>
    ///     Has the last dummy of a player take each hit for them. Anyone else in the hit takes it as ever.
    /// </summary>
    [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Damage), typeof(PlayerChoiceContext), typeof(IEnumerable<DamageTargetData>), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel), typeof(CardPlay), typeof(ModifyDamageHookType))]
    private static class Guards
    {
        public static readonly AsyncLocal<Creature?> Guarded = new();

        private static bool Prefix(
            PlayerChoiceContext choiceContext,
            IEnumerable<DamageTargetData> targetData,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            ref Task<IEnumerable<DamageResult>> __result
        )
        {
            IReadOnlyList<Creature> targets = targetData.Select(t => t.target).ToList();
            if (Changes != "guard" || Guarded.Value is not null || !targets.Any(t => t.Pets.Any(p => p.Monster is BigDummy)))
                return true;

            __result = Guard(choiceContext, targets, amount, props, dealer);
            return false;
        }

        private static async Task<IEnumerable<DamageResult>> Guard(
            PlayerChoiceContext choiceContext,
            IReadOnlyList<Creature> targets,
            decimal amount,
            ValueProp props,
            Creature? dealer
        )
        {
            List<DamageResult> results = [];

            foreach (Creature target in targets)
            {
                Creature? pet = target.Pets.LastOrDefault(p => p.Monster is BigDummy);
                Guarded.Value = pet is null ? null : target;
                results.AddRange(await CreatureCmd.Damage(choiceContext, target, amount, props, dealer!));
                if (pet is not null)
                    results.AddRange(await CreatureCmd.Damage(choiceContext, pet, amount, props, dealer!));
            }

            Guarded.Value = null;
            return results;
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.LoseHpInternal))]
    private static class Spares
    {
        private static bool Prefix(Creature __instance)
        {
            return Changes != "guard" || Guards.Guarded.Value != __instance;
        }
    }

    [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Heal), typeof(Creature), typeof(decimal), typeof(bool))]
    private static class Halves
    {
        public static readonly AsyncLocal<bool> IsHalf = new();

        private static void Prefix(ref decimal amount)
        {
            if (IsHalf.Value)
                amount = decimal.Floor(amount / 2);
        }
    }

    [HarmonyPatch(typeof(RegenPower), nameof(RegenPower.BeforeSideTurnEndEarly))]
    private static class HalvesRegen
    {
        private static void Prefix(RegenPower __instance, out bool __state)
        {
            __state = Changes == "half" && __instance.Owner.Player?.Relics.Any(r => r is TouchOfOrobas) == true;
            if (__state)
                Halves.IsHalf.Value = true;
        }

        private static void Postfix(bool __state)
        {
            if (__state)
                Halves.IsHalf.Value = false;
        }
    }

    /// <summary>
    ///     Runs what another patch keeps for a hit, which is nothing.
    /// </summary>
    [HarmonyPatch(typeof(CreatureCmd), "ApplyDamageResults")]
    private static class Confirms
    {
        private static readonly ConditionalWeakTable<DamageResult, List<Action>> kept = new();

        private static void Prefix(DamageResults results)
        {
            if (!kept.TryGetValue(results.original, out List<Action>? confirming))
                return;

            kept.Remove(results.original);
            foreach (Action confirm in confirming)
                confirm();
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardPlayed))]
    private static class Quiets
    {
        private static bool Prefix(CardPlay cardPlay, ref Task __result)
        {
            if (!cardPlay.Card.Keywords.Contains(Quiet))
                return true;

            __result = Task.CompletedTask;
            return false;
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardPlayed))]
    private static class Hushes
    {
        private static bool Prefix(CardPlay cardPlay, ref Task __result)
        {
            if (!cardPlay.Card.Keywords.Contains(Quiet))
                return true;

            __result = Task.CompletedTask;
            return false;
        }
    }

    /// <summary>
    ///     Writes down each play of a card before the card does anything.
    /// </summary>
    [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardPlayed))]
    private static class Remembers
    {
        private static readonly ConditionalWeakTable<CardPlay, object> begun = new();

        public static bool HasBegun(CardPlay play)
        {
            return begun.TryGetValue(play, out object? _);
        }

        private static void Prefix(CardPlay cardPlay)
        {
            begun.Add(cardPlay, new object());
        }
    }

    [HarmonyPatch(typeof(PlatingPower), nameof(PlatingPower.GetScaledAmountForMultiplayer), typeof(ICombatState), typeof(Creature), typeof(decimal), typeof(Creature), typeof(CardModel))]
    private static class Scales
    {
        public static readonly AsyncLocal<bool> IsExact = new();

        private static bool Prefix(decimal amount, ref decimal __result)
        {
            if (!IsExact.Value)
                return true;

            __result = amount;
            return false;
        }
    }

    /// <summary>
    ///     Leaves its note for whoever gives the power.
    /// </summary>
    [HarmonyPatch]
    private static class IsExactFor
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.FirstMethod(typeof(PowerCmd), m => m is { Name: nameof(PowerCmd.Apply), IsGenericMethod: false });
        }

        private static void Prefix()
        {
            Scales.IsExact.Value = Changes == "exact";
        }
    }

    [HarmonyPatch(typeof(CardPileCmd), nameof(CardPileCmd.AddDuringManualCardPlay))]
    private static class Marks
    {
        public static readonly ConditionalWeakTable<CardModel, object> Marked = new();

        private static void Prefix(CardModel card)
        {
            if (card is Anger)
                Marked.GetValue(card, _ => new object());
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardPlayed))]
    private static class Echoes
    {
        private static void Postfix(CardPlay cardPlay, ref Task __result)
        {
            __result = Finish(__result, cardPlay);
        }

        private static async Task Finish(Task original, CardPlay cardPlay)
        {
            await original;
            CardModel card = cardPlay.Card;

            if (Marks.Marked.TryGetValue(card, out object? _))
            {
                Marks.Marked.Remove(card);
                await CreatureCmd.GainBlock(card.Owner.Creature, 3m, ValueProp.Unpowered, null);
            }
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.TakeTurn))]
    private static class Turns
    {
        private static bool Prefix(ref Task __result)
        {
            if (Changes != "turn")
                return true;

            __result = Task.CompletedTask;
            return false;
        }
    }

    [HarmonyPatch(
        typeof(PowerCmd),
        nameof(PowerCmd.Apply),
        typeof(PlayerChoiceContext),
        typeof(PowerModel),
        typeof(Creature),
        typeof(decimal),
        typeof(Creature),
        typeof(CardModel),
        typeof(bool)
    )]
    private static class Amounts
    {
        private static void Prefix(Creature target, ref decimal amount)
        {
            if (Changes == "powers" && target.IsEnemy)
                amount++;
        }
    }

    /// <summary>
    ///     Gives <see cref="Spare"/> in place of Strength.
    /// </summary>
    [HarmonyPatch(
        typeof(PowerCmd),
        nameof(PowerCmd.Apply),
        typeof(PlayerChoiceContext),
        typeof(PowerModel),
        typeof(Creature),
        typeof(decimal),
        typeof(Creature),
        typeof(CardModel),
        typeof(bool)
    )]
    private static class Swaps
    {
        private static void Prefix(ref PowerModel power)
        {
            if (power is StrengthPower && Spare is not null)
                (power, Spare) = (Spare, null);
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyHpLost))]
    private static class Weighs
    {
        private static void Postfix(Creature target, ref decimal __result)
        {
            if (Changes == "strength")
                __result += target.GetPowerAmount<StrengthPower>();
        }
    }

    [HarmonyPatch(typeof(CreatureCmd), nameof(CreatureCmd.Heal))]
    private static class Heals
    {
        private static void Prefix(Creature creature, out Healing __state)
        {
            __state = default;
            if (Changes == "heal" && creature.IsAlive)
                __state = new Healing(creature, creature.CurrentHp, true);
        }

        private static void Postfix(Healing __state, ref Task __result)
        {
            if (__state.IsFollowed)
                __result = CreatureCmd.GainBlock(__state.Creature, __state.Before, ValueProp.Unpowered, null);
        }

        private readonly record struct Healing(Creature Creature, int Before, bool IsFollowed);
    }

    /// <summary>
    ///     Gives the holder block for each Regen, which never reaches the other side.
    /// </summary>
    [HarmonyPatch(typeof(RegenPower), nameof(RegenPower.BeforeSideTurnEndEarly))]
    private static class Grows
    {
        private static void Postfix(RegenPower __instance, ref Task __result)
        {
            if (Changes == "regen")
                __result = CreatureCmd.GainBlock(__instance.Owner, __instance.Amount, ValueProp.Unpowered, null);
        }
    }

    /// <summary>
    ///     It heals for more with each Vital Spark that has gone, which <see cref="SparkEnds"/> counts.
    /// </summary>
    [HarmonyPatch(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterPowerAmountChanged))]
    private static class SparkGrows
    {
        private static void Postfix(VitalSparkPower __instance, PowerModel power, ref Task __result)
        {
            if (Changes == "spark" && power == __instance)
                __result = CreatureCmd.Heal(__instance.Owner, 1m + gone);
        }
    }

    [HarmonyPatch(typeof(ArtifactPower), nameof(ArtifactPower.TryModifyPowerAmountReceived))]
    private static class Lets
    {
        private static void Postfix(ref bool __result)
        {
            if (Changes == "artifact")
                __result = false;
        }
    }

    [HarmonyPatch(typeof(TemporaryStrengthPower), nameof(TemporaryStrengthPower.AfterSideTurnEnd))]
    private static class LentEnds
    {
        private static void Postfix(TemporaryStrengthPower __instance, CombatSide side, ref Task __result)
        {
            if (Changes == "lent" && side == __instance.Owner.Side)
                __result = CreatureCmd.Heal(__instance.Owner, 5m);
        }
    }

    [HarmonyPatch(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterRemoved))]
    private static class SparkEnds
    {
        private static void Postfix(Creature oldOwner, ref Task __result)
        {
            if (Changes != "spark")
                return;

            gone++;
            __result = CreatureCmd.Heal(oldOwner, 1m);
        }
    }

    /// <summary>
    ///     Its patches hand each other a number that takes longer to work out than a trace may go on.
    /// </summary>
    [HarmonyPatch(typeof(MonsterModel), nameof(MonsterModel.PerformMove))]
    private static class Repeats
    {
        private static void Prefix(out int __state)
        {
            __state = 0;
            for (int i = 0; Changes == "repeat" && i < 20_000; i++)
                __state ^= i;
        }

        private static void Postfix(MonsterModel __instance, int __state, ref Task __result)
        {
            if (__state > 0)
                __result = CreatureCmd.Heal(__instance.Creature, 1m);
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnStart))]
    private static class Listeners
    {
        private static void Postfix(IReadOnlyList<Creature> participants, ref Task __result)
        {
            if (Changes == "listeners")
                __result = CreatureCmd.Heal(participants[0], 1m);
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.TakeTurn))]
    private static class Lists
    {
        private static void Prefix(List<PowerModel> ____powers)
        {
            if (Changes == "list")
                ____powers.Clear();
        }
    }

    [HarmonyPatch(
        typeof(CreatureCmd),
        nameof(CreatureCmd.GainBlock),
        typeof(Creature),
        typeof(decimal),
        typeof(ValueProp),
        typeof(CardPlay),
        typeof(bool)
    )]
    private static class Blocks
    {
        private static void Prefix(Creature creature, ref decimal amount)
        {
            if (creature == Chosen)
                amount++;
        }
    }

    [HarmonyPatch(typeof(SlipperyPower), nameof(SlipperyPower.ModifyHpLostAfterOsty))]
    private static class Reduces
    {
        private static void Postfix()
        {
            HasReduced |= Changes == "slippery";
        }
    }

    [HarmonyPatch(typeof(SlipperyPower), nameof(SlipperyPower.AfterDamageReceived))]
    private static class Consumes
    {
        private static void Postfix(Creature target, ref Task __result)
        {
            if (HasReduced)
                __result = CreatureCmd.Heal(target, 1m);
        }
    }

    /// <summary>
    ///     Looks into a pile of cards while the next hand comes about.
    /// </summary>
    [HarmonyPatch(typeof(CombatManager), "SetupPlayerTurn", MethodType.Async)]
    private static class Hands
    {
        private static readonly AccessTools.FieldRef<CardPile, List<CardModel>> cardsRef
            = AccessTools.FieldRefAccess<CardPile, List<CardModel>>("_cards");

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            return code.Prepend(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Hands), nameof(Look))));
        }

        private static void Look()
        {
            if (Changes == "hand")
                cardsRef(new CardPile(PileType.Hand)).Clear();
        }
    }

    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.AllCharacters), MethodType.Getter)]
    private static class Characters
    {
        private static void Postfix(ref IEnumerable<CharacterModel> __result)
        {
            if (Changes == "characters")
                __result = [];
        }
    }

    [HarmonyPatch(typeof(OrbQueue), nameof(OrbQueue.BeforeTurnEnd))]
    private static class Orbs
    {
        private static void Postfix(OrbQueue __instance, ref Task __result)
        {
            __result = Finish(__result, __instance);
        }

        private static async Task Finish(Task before, OrbQueue queue)
        {
            await before;

            foreach (OrbModel orb in queue.Orbs.ToArray())
            {
                if (Changes == "orbs")
                    await CreatureCmd.Heal(orb.Owner.Creature, 0m);
            }
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.TakeTurn))]
    public static class Late
    {
        private static bool Prefix(out Task __result)
        {
            __result = Task.CompletedTask;
            return false;
        }
    }

    [HarmonyPatch(typeof(FakeOrichalcum), nameof(FakeOrichalcum.BeforeSideTurnEnd))]
    private static class FreeBlock
    {
        private static void Postfix(FakeOrichalcum __instance, out Task __result)
        {
            __result = CreatureCmd.GainBlock(__instance.Owner.Creature, 1m, ValueProp.Unpowered, null);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using Shouldly;

using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds in the game's own code, and reads the line beside your bar after each thing that
///     happens.
/// </summary>
public sealed class RoundFollowerTests : IDisposable
{
    private const string WHOLE = "3 -6 ATTACK +2 WEAK_POWER = -1";

    private static readonly TimeSpan longEnough = TimeSpan.FromSeconds(30);

    private readonly Harmony harmony = new("VanillaPlusUI.RoundFollowerTests");
    private readonly List<(string What, string Line)> seen = [];

    /// <summary>
    ///     Puts the patch on that tells the follower when a turn ends.
    /// </summary>
    public RoundFollowerTests()
    {
        // Prepares the game's code before anything in it is patched.
        Headless.Start();
        harmony.CreateClassProcessor(typeof(RoundFollower)).Patch();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        RoundFollower.Stop();
        ForecastDisplay.Show(null);
        ModEntry.Failsafe.Tripped.ShouldBeFalse();
    }

    /// <summary>
    ///     The first enemy gives you Frail, and the second one hits twice.
    /// </summary>
    [GameFact]
    public void TheLineStaysAfterTheTurnAndCountsTheHitsDown()
    {
        using Fight fight = FrailThenTwoHits();
        FinishForecast();

        Play(fight, null);

        seen.ShouldBe(
            [
                (nameof(PowerReceivedEntry), WHOLE), (nameof(MonsterPerformedMoveEntry), WHOLE),
                (nameof(DamageReceivedEntry), "1 -3 ATTACK +1 WEAK_POWER = -1"),
                (nameof(DamageReceivedEntry), "0  = -0"),
                // Weak wears off by one as the enemies' turn ends.
                (nameof(PowerReceivedEntry), "0  = -0"),
            ]
        );
        fight.You.CurrentHp.ShouldBe(29);
        // The players can act again, so the next line is the feed's to show.
        RoundFollower.IsFollowing.ShouldBeFalse();
    }

    /// <summary>
    ///     The game clears the block that the attack left, and Poison hits after that. Crimson Mantle
    ///     costs 1 HP and gives its block between the two. The follower listens from the end of your turn.
    ///     The test therefore hears each change after that.
    /// </summary>
    [GameFact]
    public void TheLineKeepsYourPoisonUntilItHits()
    {
        using Fight fight = new();
        fight.You.GainBlockInternal(12);
        fight.Give<PoisonPower>(fight.You, 5).Give<CrimsonMantlePower>(fight.You, 8);
        fight.You.GetPower<CrimsonMantlePower>()!.IncrementSelfDamage();
        FinishForecast();
        List<string> changes = [];
        Creature you = fight.You;
        CombatManager.Instance.AboutToSwitchToEnemyTurn += Listen;

        try
        {
            fight.EndTurn();
        }
        finally
        {
            CombatManager.Instance.AboutToSwitchToEnemyTurn -= Listen;
        }

        changes.ShouldBe(
            [
                "2 -1 CRIMSON_MANTLE_POWER -5 POISON_POWER = -6", "0 -1 CRIMSON_MANTLE_POWER -5 POISON_POWER = -6",
                "0 -5 POISON_POWER = -5", "8 -5 POISON_POWER = -5", "8  = -0",
            ]
        );

        void Listen(CombatState _)
        {
            you.BlockChanged += Note;
            you.CurrentHpChanged += Note;
        }

        void Note(int _, int __)
        {
            changes.Add(LineOf(you));
        }
    }

    [GameFact]
    public void TheLineLeavesOnceTheGameDoesSomethingElse()
    {
        using Fight fight = FrailThenTwoHits();
        FinishForecast();
        Creature you = fight.You;

        Play(
            fight,
            entry =>
            {
                if (entry is PowerReceivedEntry)
                    you.GainBlockInternal(5);
            }
        );

        seen[0].ShouldBe((nameof(PowerReceivedEntry), ""));
        seen.ShouldAllBe(s => s.Line == "");
    }

    /// <summary>
    ///     The display keeps to the forecast that it has until the enemies are done.
    /// </summary>
    [GameFact]
    public void NoForecastStartsWhileTheEnemiesAct()
    {
        using Fight fight = FrailThenTwoHits();
        FinishForecast();
        bool isFirst = true;

        Play(
            fight,
            _ =>
            {
                RoundFollower.IsFollowing.ShouldBeTrue();
                ForecastFeed.Restart();
                OnFrame();
                ForecastFeed.Last.ShouldBeNull();
                if (!isFirst)
                    return;

                isFirst = false;
                RoundFollower.ShowChange();
                long before = GC.GetAllocatedBytesForCurrentThread();
                RoundFollower.ShowChange();
                (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
            }
        );

        isFirst.ShouldBeFalse();
    }

    /// <summary>
    ///     You can end the turn before the forecast of your last card is done.
    /// </summary>
    [GameFact]
    public void ATurnWithoutAFinishedForecastEndsWithoutALine()
    {
        using Fight fight = FrailThenTwoHits();
        ForecastFeed.Restart();
        ModelReader.Forget();

        Play(fight, null);

        seen.ShouldNotBeEmpty();
        seen.ShouldAllBe(s => s.Line == "");
    }

    /// <summary>
    ///     A hit that could have landed on any enemy leaves the others with a loss that never came.
    /// </summary>
    [GameFact]
    public void NothingOfTheLastRoundIsOnShowOnceYouCanAct()
    {
        using Fight fight = FrailThenTwoHits();
        FinishForecast();
        CombatManager.Instance.History.Changed += RoundFollower.Show;

        try
        {
            fight.EndTurn();
        }
        finally
        {
            CombatManager.Instance.History.Changed -= RoundFollower.Show;
        }

        RoundFollower.IsFollowing.ShouldBeFalse();
        AccessTools.Field(typeof(ForecastDisplay), "shown").GetValue(null).ShouldBeNull();
    }

    /// <summary>
    ///     The game ends a lost fight without ending the enemies' turn.
    /// </summary>
    [GameFact]
    public void AFightThatEndsInTheEnemiesTurnIsLetGo()
    {
        using Fight fight = FrailThenTwoHits();
        FinishForecast();
        bool isLetGo = false;

        Play(
            fight,
            entry =>
            {
                if (entry is not PowerReceivedEntry || isLetGo)
                    return;

                AccessTools.Method(typeof(ForecastFeed), "OnEnded").Invoke(null, [null]);
                isLetGo = !RoundFollower.IsFollowing && RoundFollower.Left is null;
            }
        );

        isLetGo.ShouldBeTrue();
    }

    [GameFact]
    public void ARehearsalFollowsNothing()
    {
        using Fight fight = FrailThenTwoHits();

        RoundFollower.Rehearse(fight.Forecast()!);

        RoundFollower.IsFollowing.ShouldBeFalse();
        RoundFollower.Left.ShouldBeNull();
    }

    /// <summary>
    ///     Gives you 30 HP and 3 block, against a Weak enemy that hits twice for 3 after another enemy has
    ///     made you Frail.
    /// </summary>
    private static Fight FrailThenTwoHits()
    {
        Fight fight = new(2);
        Fight.SetHp(fight.You, 30, 75);
        fight.You.GainBlockInternal(3);
        fight.Attack(fight.Enemies[1], 3, 2).Give<WeakPower>(fight.Enemies[1], 2);
        Creature giver = fight.Enemies[0];
        giver.Monster!.SetMoveImmediate(
            new MoveState(
                "FRAIL",
                _ => PowerCmd.Apply<FrailPower>(new BlockingPlayerChoiceContext(), fight.You, 2, giver, null),
                new DebuffIntent()
            ) { FollowUpStateId = giver.Monster.NextMove.Id },
            true
        );
        return fight;
    }

    /// <summary>
    ///     Plays the round, and notes your line as each enemy acts and as each thing happens to you. It
    ///     calls <paramref name="then"/> before each note.
    /// </summary>
    private void Play(Fight fight, Action<object>? then)
    {
        CombatManager.Instance.History.Changed += Note;

        try
        {
            fight.EndTurn();
        }
        finally
        {
            CombatManager.Instance.History.Changed -= Note;
        }

        return;

        void Note()
        {
            object? entry = CombatManager.Instance.History.Entries.LastOrDefault();
            bool counts = entry is PowerReceivedEntry or DamageReceivedEntry
                || (entry is MonsterPerformedMoveEntry move && move.Monster.Creature == fight.Enemies[0]);
            if (!counts || !RoundFollower.IsFollowing)
                return;

            then?.Invoke(entry!);
            seen.Add((entry!.GetType().Name, LineOf(fight.You)));
        }
    }

    private static string LineOf(Creature creature)
    {
        if (RoundFollower.Left?.Receipts.GetValueOrDefault(CreatureMap.IdOf(creature)) is not
            { } receipt)
            return "";

        RoundEnd end = RoundEnd.Of(receipt, null, PowerKeys.Of<PoisonPower>(), true);
        Sum sum = Sum.Of(receipt, null, true, Art.StandsApart);
        string causes = string.Join(" ", sum.Terms.Select(t => $"{t.Amount:+0;-0} {t.Source!.Split('.')[^1]}"));
        return $"{end.Block} {causes} = -{end.Loss}";
    }

    /// <summary>
    ///     Runs the frames of your turn until the forecast of the round is done.
    /// </summary>
    private static void FinishForecast()
    {
        ForecastFeed.EndPreview();
        ForecastFeed.Restart();

        for (int frame = 0; frame < 10_000 && ForecastFeed.Last is null; frame++)
        {
            SpinWait.SpinUntil(() => ModelReader.KnowsFight() && !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();
            OnFrame();
        }

        ForecastFeed.Last.ShouldNotBeNull();
    }

    private static void OnFrame()
    {
        AccessTools.Method(typeof(ForecastFeed), "OnFrame").Invoke(null, null);
    }
}

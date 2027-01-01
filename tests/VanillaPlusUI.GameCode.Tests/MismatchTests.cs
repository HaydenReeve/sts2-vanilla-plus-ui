using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core;
using VanillaPlusUI.Core.Display;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Tests;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

using Environment = System.Environment;
using Logger = MegaCrit.Sts2.Core.Logging.Logger;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds in the game's own code, and reads what the log says of each one.
/// </summary>
public sealed class MismatchTests : IDisposable
{
    private const string FRIEND = "A friend's account";

    private static string folder = "";
    private static bool? tick;

    private readonly ManualResetEventSlim ended = new();
    private readonly Harmony harmony = new("VanillaPlusUI.MismatchTests");
    private readonly ConcurrentQueue<(LogLevel Level, string Text)> lines = [];
    private readonly ReportSwitch real = ModEntry.Reports;

    /// <summary>
    ///     The power the tests add to the game's own.
    /// </summary>
    public static Type Added { get; } = typeof(FickleFeverPower);

    /// <summary>
    ///     Puts the patch on that tells the forecast when a turn ends, and lets the log hear everything.
    /// </summary>
    public MismatchTests()
    {
        // Prepares the game's code before anything in it is patched.
        Headless.Start();
        _ = harmony.CreateClassProcessor(typeof(RoundFollower)).Patch();
        _ = harmony.Patch(
            AccessTools.Method(typeof(PlatformUtil), nameof(PlatformUtil.GetPlayerNameRaw)),
            new HarmonyMethod(typeof(MismatchTests), nameof(NameFriend))
        );
        folder = Directory.CreateTempSubdirectory().FullName;
        _ = harmony.Patch(
            AccessTools.Method(typeof(OS), nameof(OS.GetUserDataDir)),
            new HarmonyMethod(typeof(MismatchTests), nameof(ReadFolder))
        );
        Logger.SetLogLevelForType(LogType.Generic, LogLevel.Debug);
        Log.LogCallback += Listen;
        ForecastLog.Attach();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        OtherMod.Changes = "";
        ModEntry.Reports.Set(false);
        ModEntry.Reports = real;
        ForecastLog.Detach();
        Log.LogCallback -= Listen;
        Logger.SetLogLevelForType(LogType.Generic, LogLevel.Info);
        harmony.UnpatchAll(harmony.Id);
        RoundFollower.Stop();
        ended.Dispose();
        ForecastDisplay.Show(null);
        Directory.Delete(folder, true);
        ModEntry.Failsafe.Tripped.ShouldBeFalse();
    }

    [GameFact]
    public void ARoundThatComesOutRightIsOnlyForDebugging()
    {
        using Fight fight = new();
        FinishForecast();

        _ = fight.EndTurn();

        Level("Forecast as round 1 ends").ShouldBe(LogLevel.Debug);
        Level("Result of round 1: MATCH at 100%").ShouldBe(LogLevel.Debug);
        lines.ShouldNotContain(l => l.Text.Contains("Mismatch report", StringComparison.Ordinal));
    }

    /// <summary>
    ///     The first player ends their turn before the forecast has finished, as happens after another
    ///     player's card.
    /// </summary>
    [GameFact]
    public void ACoopRoundIsComparedWithTheForecastAsTheLastPlayerEndsTheirTurn()
    {
        using Fight fight = new(playerCount: 2);
        FinishForecast();
        ForecastFeed.Restart();
        CombatManager.Instance.SetReadyToEndTurn(fight.Me, true);
        lines.ShouldNotContain(l => l.Text.Contains("round 1", StringComparison.Ordinal));
        FinishForecast();

        _ = fight.EndTurn();

        Level("Result of round 1: MATCH").ShouldBe(LogLevel.Debug);
        lines.ShouldNotContain(l => l.Text.Contains("No forecast", StringComparison.Ordinal));
    }

    /// <summary>
    ///     A card can end the turn as it resolves, and no frame is left to finish a forecast of what it
    ///     did.
    /// </summary>
    [GameTheory]
    [InlineData("reading", "the code of something new in the fight is still being read")]
    [InlineData("working", "the background work on the fight isn't done")]
    [InlineData("asking", "the fight raised a question that needs background work")]
    [InlineData("slow", @"\d+\.\d ms wasn't enough")]
    [InlineData("large", "the round has too many outcomes")]
    public void ARoundWithoutAForecastSaysWhatStoodInTheWay(string cause, string reason)
    {
        using Fight fight = new(3, rule: RuleTests.Added[0]);
        ICombatState combat = fight.You.CombatState!;
        for (int i = 0; i < 5 && cause == "slow"; i++)
            _ = fight.AddOrb(typeof(LightningOrb), 5);

        if (cause == "large")
            _ = fight.Attack(fight.Enemies[0], 1, ForecastRunner.MAX_EFFECTS + 1);

        _ = fight.Forecast();
        ForecastFeed.Restart();
        SpinWait.SpinUntil(ModelReader.KnowsFight, 30_000).ShouldBeTrue();
        if (cause == "reading")
            ModelReader.Forget();
        else if (cause == "asking")
            KnownAnswers.Forget();
        else if (cause == "large")
            FeedTests.Finish();
        else if (cause == "working")
            _ = KnownAnswers.TryWith(() => _ = KnownAnswers.Get(combat, cause, true, _ => ended.Wait(1_000)));

        _ = fight.EndTurn();
        ended.Set();

        Text("No forecast for round 1").ShouldMatch($"No forecast for round 1: {reason}\\.$");
    }

    /// <summary>
    ///     Only the enemy with the Poison comes out wrong.
    /// </summary>
    [GameFact]
    public void ARoundThatComesOutWrongNamesTheCreature()
    {
        using Fight fight = new(2, playerCount: 2);
        Creature enemy = fight.Enemies[0];

        PlayWithUnseenPoison(fight, enemy);

        string result = Text("Result of round 1: MISMATCH");
        Level(result).ShouldBe(LogLevel.Info);
        result.ShouldContain($"#{enemy.CombatId}: 37 HP 0 block, MISMATCH, forecast 40 HP 0 block (100%)");
        result.ShouldContain($"#{fight.Enemies[1].CombatId}: 40 HP 0 block, match at 100%");
        Report().ShouldNotBeEmpty();
        lines.ShouldNotContain(l => l.Text.Contains(FRIEND, StringComparison.Ordinal));
#if DEBUG
        string changes = Text("What changed");
        changes.ShouldContain($"#{enemy.CombatId} HP 40 -> 37 by PoisonPower");
        changes.ShouldNotContain($"#{fight.Enemies[1].CombatId} HP");

        _ = AccessTools.Method(typeof(ForecastLog), "LogCount").Invoke(null, null);
        Level("Fight over: 0 rounds right, 1 wrong, 0 without a forecast.").ShouldBe(LogLevel.Info);
#endif
    }

    /// <summary>
    ///     Your Poison hits once the round is over, and the forecast counts it.
    /// </summary>
    [GameTheory]
    [InlineData(80, false, 65)]
    [InlineData(15, false, 0)]
    [InlineData(15, true, 24)]
    public void ARoundIsComparedOnceYourPoisonHasHit(int hp, bool hasFairy, int left)
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, hp, 80);
        _ = fight.Give<PoisonPower>(fight.You, 5);
        if (hasFairy)
            _ = fight.GivePotion(typeof(FairyInABottle));
        FinishForecast();

        _ = fight.EndTurn();
        EndFight(fight);

        Text("Result of round 1: MATCH at 100%").ShouldContain($"#{fight.You.CombatId}: {left} HP 0 block, match");
    }

    /// <summary>Osty dies with you.</summary>
    [GameFact]
    public void YourPoisonTakesOstyWithYou()
    {
        using Fight fight = new();
        fight.SummonOsty(30);
        Creature osty = fight.Me.Osty!;
        Fight.SetHp(fight.You, 5, 80);
        _ = fight.Give<PoisonPower>(fight.You, 5);
        FinishForecast();

        _ = fight.EndTurn();
        EndFight(fight);

        Text("Result of round 1: MATCH at 100%").ShouldContain($"#{osty.CombatId}: 0 HP 0 block, match");
    }

    /// <summary>
    ///     Your extra turn never starts when its Poison kills you, and the enemies act next.
    /// </summary>
    [GameFact]
    public void AnExtraTurnThatYouDieInIsComparedWithoutTheEnemiesTurn()
    {
        using Fight fight = new(playerCount: 2);
        Creature friend = fight.Others.Single();
        Fight.SetHp(fight.You, 5, 80);
        _ = fight.Give<PoisonPower>(fight.You, 5).Give<ExtraTurnPower>(fight.You, 1);
        FinishForecast();

        CombatManager.Instance.PlayerEndedTurn += ReadyFriend;

        try
        {
            _ = fight.EndTurn();
        }
        finally
        {
            CombatManager.Instance.PlayerEndedTurn -= ReadyFriend;
        }

        Text("Result of round 1: MATCH at 100%").ShouldContain($"#{friend.CombatId}: 80 HP 0 block, match");

        void ReadyFriend(Player player, bool _)
        {
            if (player == friend.Player)
                CombatManager.Instance.SetReadyToBeginEnemyTurn(player);
        }
    }

    [GameFact]
    public void AWrongRoundHasTheHpAfterYourPoison()
    {
        using Fight fight = new();

        PlayWithUnseenPoison(fight, fight.You);

        Text("Result of round 1: MISMATCH")
            .ShouldContain($"#{fight.You.CombatId}: 67 HP 0 block, MISMATCH, forecast 70 HP 0 block (100%)");
        Report().ShouldContain("\"after\":{\"hp\":67,");
    }

    /// <summary>
    ///     Inferno costs you 1 HP before your Poison hits. It burns the enemy too, after the forecast's
    ///     end, which can win the fight before your Poison.
    /// </summary>
    [GameTheory]
    [InlineData(40, 64, "MATCH at 100%", "64 HP 0 block, match")]
    [InlineData(6, 69, "PARTIAL", "not compared because the fight ended")]
    public void InfernoIsPartOfTheRound(int enemyHp, int hp, string verdict, string you)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, enemyHp, 40);
        _ = fight.Give<PoisonPower>(fight.You, 5).Give<InfernoPower>(fight.You, 6);
        fight.You.GetPower<InfernoPower>()!.IncrementSelfDamage();
        FinishForecast();

        _ = fight.EndTurn();
        EndFight(fight);

        fight.You.CurrentHp.ShouldBe(hp);
        string text = Text($"Result of round 1: {verdict}");
        text.ShouldContain(you);
        text.ShouldContain($"#{enemy.CombatId}: {enemyHp} HP 0 block, match");
    }

    /// <summary>
    ///     An enemy or a card of yours hits you as your turn starts, which no forecast counts. Your HP
    ///     after both hits says nothing about it, even when they kill you.
    /// </summary>
    [GameTheory]
    [InlineData(false, 80, 64, "its turn started another way")]
    [InlineData(false, 16, 0, "the fight ended")]
    [InlineData(true, 80, 64, "its turn started another way")]
    [InlineData(true, 16, 0, "the fight ended")]
    public void SomethingElseThatHitsBeforeYourPoisonIsNoMismatch(bool isCard, int hp, int left, string reason)
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, hp, 80);
        _ = fight.Give<PoisonPower>(fight.You, 5);
        CardModel strike = fight.Add(PileType.Draw, typeof(StrikeIronclad));
        Creature you = fight.You;
        Creature dealer = isCard ? you : fight.Enemies[0];
        FinishForecast();
        CombatManager.Instance.TurnEnded += Hit;

        try
        {
            _ = fight.EndTurn();
        }
        finally
        {
            CombatManager.Instance.TurnEnded -= Hit;
        }

        EndFight(fight);

        fight.You.CurrentHp.ShouldBe(left);
        Text("Result of round 1: PARTIAL").ShouldContain($"not compared because {reason}");

        void Hit(CombatState combat)
        {
            if (combat.CurrentSide == CombatSide.Player)
            {
                _ = CreatureCmd.Damage(
                    new ThrowingPlayerChoiceContext(),
                    you,
                    1m,
                    ValueProp.Unpowered,
                    dealer,
                    isCard ? strike : null,
                    null
                );
            }
        }
    }

    [GameFact]
    public void TheReportOfAWrongRoundHoldsBothSidesOfIt()
    {
        using Fight fight = new(damage: 10, playerCount: 2);
        Creature enemy = fight.Enemies[0];
        _ = fight.Give<StrengthPower>(enemy, 2);

        PlayWithUnseenPoison(fight, enemy);

        string text = Report();
        Level(text).ShouldBe(LogLevel.Info);
        text.ShouldNotContain("\n");
        JsonElement report = JsonDocument.Parse(text[text.IndexOf('{', StringComparison.Ordinal)..]).RootElement;
        report.GetProperty("verdict").GetString().ShouldBe("mismatch");
        report.GetProperty("round").GetInt32().ShouldBe(1);
        report.GetProperty("playerCount").GetInt32().ShouldBe(2);
        report.GetProperty("isMultiplayer").GetBoolean().ShouldBeTrue();
        report.GetProperty("hasUnmarkedMismatch").GetBoolean().ShouldBeTrue();
        report.GetProperty("encounterId").GetString().ShouldBe("ENCOUNTER.MOCK_MONSTER_ENCOUNTER");
        JsonElement wrong = report
            .GetProperty("creatures")
            .EnumerateArray()
            .Single(c => c.GetProperty("slot").GetInt32() == enemy.CombatId);
        wrong.GetProperty("model").GetString().ShouldBe("MONSTER.MOCK_ATTACK_MONSTER");
        wrong.GetProperty("before").GetProperty("hp").GetInt32().ShouldBe(40);
        wrong.GetProperty("before").GetProperty("powers").GetProperty("POWER.STRENGTH_POWER").GetInt32().ShouldBe(2);
        wrong.GetProperty("planned")[0].GetProperty("damage").GetDecimal().ShouldBe(10m);
        wrong.GetProperty("forecast")[0].GetProperty("hp").GetInt32().ShouldBe(40);
        wrong.GetProperty("after").GetProperty("hp").GetInt32().ShouldBe(37);
        wrong.GetProperty("fits").GetBoolean().ShouldBeFalse();
        report
            .GetProperty("history")
            .EnumerateArray()
            .ShouldContain(e => e.GetProperty("kind").GetString() == "DamageReceived"
                && e.GetProperty("slot").GetInt32() == enemy.CombatId
                && e.GetProperty("amount").GetDecimal() == 3m
            );
    }

    /// <summary>
    ///     Doom would kill the enemy after its attack, and the Poison does so before that. So its HP is
    ///     right, and your block isn't.
    /// </summary>
    [GameFact]
    public void AFightThatEndsWithOtherBlockThanForecastIsNoMatch()
    {
        using Fight fight = new(damage: 10);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 3, 40);
        _ = fight.Give<DoomPower>(enemy, 3);
        fight.You.GainBlockInternal(12m);
        // The button that ends your turn does this, and the game undoes it as the fight ends.
        CombatManager.Instance.OnEndedTurnLocally();

        PlayWithUnseenPoison(fight, enemy);

        string result = Text("Result of round 1: BLOCK MISMATCH, only the HP fits, at 100% (the fight ended)");
        Level(result).ShouldBe(LogLevel.Info);
        result.ShouldContain("12 block, MISMATCH, forecast 80 HP 2 block");
        Report().ShouldContain("\"verdict\":\"blockMismatch\"");
    }

    /// <summary>
    ///     The first enemy's attack ends the fight before the second gets the block of its Plating.
    /// </summary>
    [GameFact]
    public void ALostFightDoesNotCompareTheEnemiesThatNeverActed()
    {
        using Fight fight = new(2, 200);
        _ = fight.Give<PlatingPower>(fight.Enemies[1], 5);
        FinishForecast();

        _ = fight.EndTurn();
        EndFight(fight);

        string result = Text("Result of round 1: PARTIAL");
        result.ShouldContain($"#{fight.You.CombatId}: 0 HP 0 block, match at 100%");
        result.ShouldContain("forecast 40 HP 5 block (100%), not compared because the fight ended");
    }

    /// <summary>
    ///     To abandon a run kills its players, which no forecast says.
    /// </summary>
    [GameFact]
    public void AnAbandonedRunHasNoResult()
    {
        using Fight fight = new();
        MethodInfo abandon = AccessTools.PropertySetter(typeof(RunManager), nameof(RunManager.IsAbandoned));
        _ = abandon.Invoke(RunManager.Instance, [true]);

        try
        {
            PlayWithUnseenPoison(fight, fight.Enemies[0]);
        }
        finally
        {
            _ = abandon.Invoke(RunManager.Instance, [false]);
        }

        Level("Round 1 has no result, because its fight was abandoned.").ShouldBe(LogLevel.Info);
        lines.ShouldNotContain(l => l.Text.Contains("Result of round", StringComparison.Ordinal));
    }

    [GameFact]
    public void NothingIsComparedWhileTheForecastIsOff()
    {
        using Fight fight = new();
        FinishForecast();
        ForecastDisplay.StartOff();

        try
        {
            _ = fight.EndTurn();
        }
        finally
        {
            ForecastDisplay.Toggle();
        }

        ForecastDisplay.IsOn.ShouldBeTrue();
        lines.ShouldNotContain(l => l.Text.Contains("round 1", StringComparison.Ordinal));
    }

    [GameFact]
    public void ABoxLeftEmptyListensToNothingAndSendsNothing()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        Changes().Clear();

        ModEntry.Reports.Set(false);
        using Fight fight = new();
        PlayWithUnseenPoison(fight, fight.Enemies[0]);

        Listeners().ShouldBe(0);
        // Only code that captures a stack trace adds to this list.
        Changes().Count.ShouldBe(0);
        ModEntry.Reports.Sender.ShouldBeNull();
        lines.ShouldNotContain(l => l.Text.Contains("round 1", StringComparison.Ordinal));
        service.Requests.ShouldBeEmpty();
    }

    [GameFact]
    public void ATickedBoxSendsTheWrongRoundThatTheLogShows()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        Changes().Clear();

        ModEntry.Reports.Set(true);
        using Fight fight = new();
        PlayWithUnseenPoison(fight, fight.Enemies[0]);
        WaitFor(service, 1);

        (string head, string body) = service.Requests.Single();
        head.ShouldStartWith("POST /v1/vanilla-plus-ui/mismatch ");
        Report().ShouldEndWith(body);
#if !DEBUG
        Changes().Count.ShouldBe(0);
#endif
    }

    [GameFact]
    public void AnUntickedBoxDropsWhatWaits()
    {
        using FakeService service = new(null);
        ModEntry.Reports = new ReportSwitch(service.Address);
        ModEntry.Reports.Set(true);
        using Fight fight = new();
        PlayWithUnseenPoison(fight, fight.Enemies[0]);
        WaitFor(service, 1);
        Task waiting = ModEntry.Reports.Sender!.SendMismatch("{}");

        ModEntry.Reports.Set(false);

        waiting.Wait(TimeSpan.FromSeconds(3)).ShouldBeTrue();
        Listeners().ShouldBe(0);
        service.Requests.Count.ShouldBe(1);
    }

    /// <summary>
    ///     A play-test build logs before the player agrees to anything, and that must not go out later.
    /// </summary>
    [GameFact]
    public void ARoundThatBeganBeforeTheTickIsDropped()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address) { AlwaysLogs = true };
        ModEntry.Reports.Set(false);
        using Fight fight = new();
        CombatManager.Instance.AboutToSwitchToEnemyTurn += Tick;

        try
        {
            PlayWithUnseenPoison(fight, fight.Enemies[0]);
        }
        finally
        {
            CombatManager.Instance.AboutToSwitchToEnemyTurn -= Tick;
        }

        ModEntry.Reports.IsOn.ShouldBeTrue();
        lines.ShouldNotContain(l => l.Text.Contains("Result of round", StringComparison.Ordinal));

        static void Tick(CombatState _)
        {
            ModEntry.Reports.Set(true);
        }
    }

    /// <summary>
    ///     The file of an earlier version can still say that the box is ticked.
    /// </summary>
    [GameFact]
    public void ABuildWithNoAddressHasNothingToTick()
    {
        ModEntry.Reports = new ReportSwitch("");

        ModEntry.Reports.Set(true);

        (ModEntry.Reports.IsOffered, ModEntry.Reports.IsOn).ShouldBe((false, false));
        ModEntry.Reports.Sender.ShouldBeNull();
        Listeners().ShouldBe(0);
    }

    [GameFact]
    public void TheAddressIsEmptyOrSecure()
    {
        (ReportSwitch.SERVICE.Length == 0 || ReportSwitch.SERVICE.StartsWith("https://", StringComparison.Ordinal))
            .ShouldBeTrue();
    }

    /// <summary>
    ///     Each settings screen makes a box, and only the first may bring back the tick of the last
    ///     launch.
    /// </summary>
    [GameFact]
    public void ASavedTickComesBackOnce()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        RememberTick(true);

        ModEntry.Reports.Restore();
        ModEntry.Reports.IsOn.ShouldBeTrue();
        ModEntry.Reports.Set(false);
        ModEntry.Reports.Restore();

        ModEntry.Reports.IsOn.ShouldBeFalse();
    }

    /// <summary>
    ///     The first of these happens before the main menu, where the box is.
    /// </summary>
    [GameTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnErrorGoesOutOnceAndOnlyWithTheBoxTicked(bool isTicked)
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        RememberTick(isTicked);

        Fail(1);
        service.Requests.ShouldBeEmpty();
        ModEntry.Reports.Restore();
        Fail(2);
        Fail(1);
        if (isTicked)
            WaitFor(service, 2);

        ModEntry.Reports.Set(true);
        // The sender sends in order, so this comes after anything that was let through.
        Fail(3);
        WaitFor(service, isTicked ? 3 : 1);

        (string Head, string Body)[] requests = [.. service.Requests];
        requests.ShouldAllBe(r => r.Head.StartsWith("POST /v1/vanilla-plus-ui/error "));
        requests[^1].Body.ShouldContain("\"effect\":\"skipped\",\"during\":\"Step 3\"");

        static void Fail(int step)
        {
            ModEntry.Failsafe.Attempt(() => throw new InvalidOperationException(), $"Step {step}");
        }
    }

    /// <summary>
    ///     An exception with a name and a path in it stops the last forecast of the turn. That puts a
    ///     <c>?</c> on the wrong round, so only the error goes out.
    /// </summary>
    [GameFact]
    public void AWrongRoundWithAQuestionMarkStaysInTheLogAndAnErrorGoesOutWithoutItsText()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        ModEntry.Reports.Set(true);
        using Fight fight = new();
        _ = harmony.Patch(
            AccessTools.Method(typeof(TurnLossCaps), nameof(TurnLossCaps.Counters)),
            new HarmonyMethod(typeof(MismatchTests), nameof(Throw))
        );
        FinishForecast();
        // A fight stops at a problem that the log knows of, and the log names this one only once.
        Headless.Problems.Clear();

        PlayWithUnseenPoison(fight, fight.Enemies[0]);
        string logged = Report();
        // The sender sends in order, so this comes after anything that the round let through.
        ModEntry.Failsafe.Attempt(() => throw new InvalidOperationException());
        WaitFor(service, 2);

        lines.ShouldContain(l => l.Text.Contains(@"Players\Alex", StringComparison.Ordinal));
        logged.ShouldContain($"\"notPreviewed\":[\"{ForecastRun.FAULT}\"]");
        service.Requests.ShouldAllBe(r => r.Head.StartsWith("POST /v1/vanilla-plus-ui/error "));
        string sent = string.Join("\n", service.Requests);
        sent.ShouldContain("\"effect\":\"skipped\"");
        sent.ShouldContain("VanillaPlusUI.Forecast.");
        sent.ShouldNotContain("Alex");
    }

    /// <summary>
    ///     The first launch crashes. The second one, after an update, has the box ticked and reports it.
    /// </summary>
    [GameFact]
    public void TheNextLaunchReportsTheWorkThatTheGameEndedIn()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        ModEntry.Reports.Set(true);
        _ = ModEntry.Failsafe.LastWork.ShouldNotBeNull();
        ModEntry.Reports.Set(false);
        ModEntry.Failsafe.LastWork.ShouldBeNull();
        string file = Directory.GetFiles(folder).ShouldHaveSingleItem();
        byte[] left = File.ReadAllBytes(file);
        "Tick"u8.CopyTo(left);
        File.WriteAllBytes(file, left);

        ModEntry.Failsafe.Attempt(() => ModEntry.Reports.Set(true));

        WaitFor(service, 1);
        service.Requests.Single().Body.ShouldContain("\"effect\":\"endedDuring\",\"during\":\"Tick\"}");
        ModEntry.Reports.Set(false);
        File.ReadAllBytes(file)[0].ShouldBe((byte)0);
    }

    /// <summary>
    ///     A game update can remove something that the mod patches, and something that it needs to follow
    ///     rounds. The settings must still show the box. The other patches never go on here, because to
    ///     take them off would also take them from the tests that put on the same ones.
    /// </summary>
    [GameFact]
    public void AModThatFailsToLoadReportsItAndLeavesOnlyTheBox()
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        RememberTick(true);
        Harmony mod = new("VanillaPlusUI");
        MethodInfo detach = AccessTools.Method(typeof(ForecastLog), nameof(ForecastLog.Detach));
        _ = harmony.Patch(detach, new HarmonyMethod(typeof(MismatchTests), nameof(Throw)));
        _ = harmony.Patch(
            AccessTools.Method(typeof(Harmony), nameof(Harmony.PatchAll), [typeof(Assembly)]),
            new HarmonyMethod(typeof(MismatchTests), nameof(Throw))
        );

        try
        {
            ModEntry.Initialize();

            mod.GetPatchedMethods().ShouldBe([AccessTools.Method(typeof(NSettingsScreen), "_Ready")]);
            AccessTools.Field(typeof(SettingsRow), "hasSwitch").GetValue(null).ShouldBe(false);
            ModEntry.Reports.Restore();
            WaitFor(service, 2);
            const string FAILURE = "\"effect\":\"notLoaded\",\"during\":\"Initialize\"";
            service.Requests.Count(r => r.Body.Contains(FAILURE, StringComparison.Ordinal)).ShouldBe(1);
        }
        finally
        {
            harmony.Unpatch(detach, HarmonyPatchType.Prefix, harmony.Id);
            mod.UnpatchAll(mod.Id);
            _ = AccessTools
                .PropertySetter(typeof(Failsafe), nameof(Failsafe.Tripped))
                .Invoke(ModEntry.Failsafe, [false]);
            AccessTools.Field(typeof(Failsafe), "puttingBack").SetValue(ModEntry.Failsafe, false);
        }
    }

    /// <summary>
    ///     The question is only for a player who has the box and has never chosen. No is saved before the
    ///     box opens. A game that ends while it is open doesn't ask again at the next launch.
    /// </summary>
    [GameTheory]
    [InlineData(null, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void OnlyAPlayerWhoNeverChoseIsAsked(bool? choice, bool isAsked)
    {
        using FakeService service = new();
        ModEntry.Reports = new ReportSwitch(service.Address);
        RememberTick(choice);
        _ = harmony.Patch(
            AccessTools.Method(typeof(SavedSwitch), nameof(SavedSwitch.Save)),
            new HarmonyMethod(typeof(MismatchTests), nameof(SaveTick))
        );

        ModEntry.Reports.IsUndecided.ShouldBeFalse();
        ModEntry.Reports.Restore();
        ModEntry.Reports.IsUndecided.ShouldBe(isAsked);
        if (!isAsked)
            return;

        ModEntry.Reports.Decline().ShouldBeTrue();
        (ModEntry.Reports.IsUndecided, ModEntry.Reports.IsOn, tick).ShouldBe((false, false, false));

        ModEntry.Reports.Switch();
        (ModEntry.Reports.IsUndecided, ModEntry.Reports.IsOn, tick).ShouldBe((false, true, true));
    }

    /// <summary>
    ///     A no that is lost would bring the question back at each launch.
    /// </summary>
    [GameFact]
    public void AnAnswerThatCannotBeSavedIsKnown()
    {
        ModEntry.Reports = new ReportSwitch("http://127.0.0.1");
        RememberTick(null);
        _ = harmony.Patch(
            AccessTools.Method(typeof(SavedSwitch), nameof(SavedSwitch.Save)),
            new HarmonyMethod(typeof(MismatchTests), nameof(Skip))
        );

        ModEntry.Reports.Decline().ShouldBeFalse();
    }

    [GameFact]
    public void TheQuestionFollowsTheMainMenuAndNamesTheBox()
    {
        Harmony mod = new("VanillaPlusUI.Question");

        try
        {
            ReportQuestion.Attach(mod);

            mod
                .GetPatchedMethods()
                .ShouldBe(
                    [
                        AccessTools.Method(typeof(NMainMenu), "_Ready"),
                        AccessTools.Method(typeof(NModalContainer), nameof(NModalContainer.Add)),
                        AccessTools.Method(typeof(NSubmenuStack), nameof(NSubmenuStack.Push)),
                    ],
                    true
                );
        }
        finally
        {
            mod.UnpatchAll(mod.Id);
        }

        TipPhrases phrases = TipPhrases.In("eng");
        ReportQuestion.DetailsOf(phrases).ShouldContain($" [gold]{phrases.SendReports}[/gold] ");
    }

    [GameFact]
    public void TheTooltipOfTheBoxSaysWhatItSends()
    {
        TipPhrases phrases = TipPhrases.In("eng");

        HoverTip tip = SettingsRow.TipOf(phrases);

        (tip.Title, tip.Description).ShouldBe((phrases.SendReports, phrases.SendReportsDetails));
    }

    /// <summary>
    ///     A player's build doesn't attach the log until they tick the box, and one that does attaches it
    ///     once.
    /// </summary>
    [GameFact]
    public void ALogThatIsNotAttachedListensToNothing()
    {
        ForecastLog.Attach();
        Listeners().ShouldBe(5);

        ForecastLog.Detach();
        ForecastLog.Detach();
        lines.Clear();
        using Fight fight = new();
        PlayWithUnseenPoison(fight, fight.Enemies[0]);

        Listeners().ShouldBe(0);
        lines.ShouldBeEmpty();
    }

    /// <summary>
    ///     Returns the log's list of what changed the creatures, and what code did it.
    /// </summary>
    private static IList Changes()
    {
        return (IList)AccessTools.Field(typeof(ForecastLog), "changes").GetValue(null)!;
    }

    /// <summary>
    ///     Makes this the choice that the last launch saved.
    /// </summary>
    private void RememberTick(bool? isTicked)
    {
        tick = isTicked;
        _ = harmony.Patch(
            AccessTools.PropertyGetter(typeof(SavedSwitch), nameof(SavedSwitch.IsOn)),
            new HarmonyMethod(typeof(MismatchTests), nameof(ReadTick))
        );
    }

    private static bool ReadTick(out bool? __result)
    {
        __result = tick;
        return false;
    }

    private static bool SaveTick(bool isOn)
    {
        tick = isOn;
        return false;
    }

    private static bool Skip()
    {
        return false;
    }

    private static bool ReadFolder(out string __result)
    {
        __result = folder;
        return false;
    }

    private static void Throw()
    {
        throw new InvalidOperationException(
            @"Players\Alex\save is broken",
            new InvalidOperationException("Alex broke it")
        );
    }

    private static void WaitFor(FakeService service, int requests)
    {
        SpinUntil(() => service.Requests.Count == requests);
    }

    private static void SpinUntil(Func<bool> condition)
    {
        SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(30)).ShouldBeTrue();
    }

    /// <summary>
    ///     Counts the handlers of the log in the events of the fight.
    /// </summary>
    private static int Listeners()
    {
        return typeof(CombatManager)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(f => f.FieldType.IsAssignableTo(typeof(Delegate)))
            .Select(f => (Delegate?)f.GetValue(CombatManager.Instance))
            .SelectMany(d => d?.GetInvocationList() ?? [])
            .Count(d => d.Method.DeclaringType == typeof(ForecastLog));
    }

    /// <summary>
    ///     Tells the log that the fight is over. The game's own event has no room to give here.
    /// </summary>
    private static void EndFight(Fight fight)
    {
        CombatRoom room = new((CombatState)fight.You.CombatState!);
        _ = AccessTools.Method(typeof(ForecastLog), "OnCombatEnded").Invoke(null, [room]);
    }

    private static bool NameFriend(out string __result)
    {
        __result = FRIEND;
        return false;
    }

    /// <summary>
    ///     Plays a round that gives <paramref name="enemy"/> 3 Poison after the players' turn, which the
    ///     forecast can't know about.
    /// </summary>
    private static void PlayWithUnseenPoison(Fight fight, Creature enemy)
    {
        FinishForecast();
        CombatManager.Instance.AboutToSwitchToEnemyTurn += Poison;

        try
        {
            _ = fight.EndTurn();
        }
        finally
        {
            CombatManager.Instance.AboutToSwitchToEnemyTurn -= Poison;
        }

        void Poison(CombatState combat)
        {
            _ = fight.Give<PoisonPower>(enemy, 3);
        }
    }

    private static void FinishForecast()
    {
        ForecastFeed.EndPreview();
        ForecastFeed.Restart();
        FeedTests.Finish();
        _ = ForecastFeed.Last.ShouldNotBeNull();
    }

    /// <summary>
    ///     Waits for the report, which a background thread writes.
    /// </summary>
    private string Report()
    {
        const string START = "[VanillaPlusUI] Mismatch report: {";
        SpinUntil(() => lines.Any(l => l.Text.StartsWith(START, StringComparison.Ordinal)));
        return Text(START);
    }

    private LogLevel Level(string part)
    {
        return lines.Single(l => l.Text.Contains(part, StringComparison.Ordinal)).Level;
    }

    private string Text(string part)
    {
        return lines.Single(l => l.Text.Contains(part, StringComparison.Ordinal)).Text;
    }

    private void Listen(LogLevel level, string line, int skipFrames)
    {
        if (line.StartsWith("[VanillaPlusUI]", StringComparison.Ordinal))
            lines.Enqueue((level, line));
    }

    /// <summary>
    ///     Would hurt its owner as their turn starts and as it ends, if the process had a negative ID.
    /// </summary>
    internal sealed class FickleFeverPower : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override Task AfterSideTurnStart(
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            return Hurt(side);
        }

        public override Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            return Hurt(side);
        }

        private async Task Hurt(CombatSide side)
        {
            if (side == Owner.Side && Environment.ProcessId < 0)
            {
                await CreatureCmd.Damage(
                    new ThrowingPlayerChoiceContext(),
                    Owner,
                    Amount,
                    ValueProp.Unpowered,
                    null,
                    null
                );
            }
        }
    }

#if DEBUG
    /// <summary>
    ///     A heal that the attack takes away again shows, and so does HP lost with block left.
    /// </summary>
    [GameFact]
    public void ARoundThatComesOutRightSaysWhatHappenedToEveryone()
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, 30, 80);
        _ = fight.Give<RegenPower>(fight.You, 10);
        FinishForecast();

        _ = fight.EndTurn();

        string right = Text("Round 1 was right");
        Level(right).ShouldBe(LogLevel.Info);
        right.ShouldContain($"#{fight.You.CombatId} +10 -10 to 30 HP 0 block;");
        right.ShouldContain($"#{fight.Enemies[0].CombatId} to 40 HP 0 block.");
    }

    /// <summary>
    ///     The forecast can't follow either hook of the power.
    /// </summary>
    [GameFact]
    public void AQuestionMarkGetsEveryReasonForIt()
    {
        using Fight fight = new();
        _ = fight.Give<FickleFeverPower>(fight.Enemies[0], 3);
        FinishForecast();

        _ = fight.EndTurn();

        string id = ModelDb.Power<FickleFeverPower>().Id.ToString();
        string[] reasons = lines
            .Select(l => l.Text)
            .Where(l => l.Contains($"The ? of {id}", StringComparison.Ordinal))
            .ToArray();
        reasons.ShouldContain(l => l.Contains(nameof(FickleFeverPower.AfterSideTurnStart), StringComparison.Ordinal));
        reasons.ShouldContain(l => l.Contains(nameof(FickleFeverPower.AfterSideTurnEnd), StringComparison.Ordinal));
    }

    [GameFact]
    public void AQuestionMarkNamesThePatchBehindIt()
    {
        using Fight fight = new();
        OtherMod.Changes = "damage";
        FinishForecast();

        _ = fight.EndTurn();

        Text("The ? of Damage").ShouldContain("Losses.Prefix on Creature.LoseHpInternal");
        Report().ShouldNotBeEmpty();
    }

    /// <summary>
    ///     A patch on how much of a power an enemy gets in co-op shows like one on the command.
    /// </summary>
    [GameFact]
    public void AQuestionMarkNamesThePatchOnHowAPowerScales()
    {
        using Fight fight = new(playerCount: 2);
        Creature enemy = fight.Enemies[0];
        enemy.Monster!.SetMoveImmediate(
            new MoveState(
                "ARMOUR",
                async _ => await PowerCmd.Apply<PlatingPower>(
                    new ThrowingPlayerChoiceContext(),
                    enemy,
                    5m,
                    enemy,
                    null
                ),
                new BuffIntent()
            ) { FollowUpStateId = enemy.Monster.NextMove.Id }
        );
        FinishForecast();

        _ = fight.EndTurn();

        Text("The ? of Apply").ShouldContain("Scales.Prefix on PlatingPower.GetScaledAmountForMultiplayer");
    }
#endif
}

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

using Shouldly;

using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Logger = MegaCrit.Sts2.Core.Logging.Logger;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds in the game's own code, and reads what the log says of each one.
/// </summary>
public sealed class MismatchTests : IDisposable
{
    private const string FRIEND = "A friend's account";

    private readonly Harmony harmony = new("VanillaPlusUI.MismatchTests");
    private readonly ConcurrentQueue<(LogLevel Level, string Text)> lines = [];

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
        Logger.SetLogLevelForType(LogType.Generic, LogLevel.Debug);
        Log.LogCallback += Listen;
        ForecastLog.Attach();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        ForecastLog.Detach();
        Log.LogCallback -= Listen;
        Logger.SetLogLevelForType(LogType.Generic, LogLevel.Info);
        harmony.UnpatchAll(harmony.Id);
        RoundFollower.Stop();
        ForecastDisplay.Show(null);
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
    ///     The first enemy's attack ends the fight, so the second never gets the block of its Plating.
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

    /// <summary>
    ///     A player's build never attaches the log, and one that does attaches it once.
    /// </summary>
    [GameFact]
    public void ALogThatIsNotAttachedListensToNothing()
    {
        ForecastLog.Attach();
        Listeners().ShouldBe(4);

        ForecastLog.Detach();
        ForecastLog.Detach();
        lines.Clear();
        using Fight fight = new();
        PlayWithUnseenPoison(fight, fight.Enemies[0]);

        Listeners().ShouldBe(0);
        lines.ShouldBeEmpty();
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
        SpinWait
            .SpinUntil(
                () => lines.Any(l => l.Text.StartsWith(START, StringComparison.Ordinal)),
                TimeSpan.FromSeconds(30)
            )
            .ShouldBeTrue();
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
}

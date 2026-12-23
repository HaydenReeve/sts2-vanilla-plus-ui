using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Display;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Debug and play-test builds only: logs the forecast as the players' turn ends, then whether the
///     game did what it said. A debug build also checks dispatch parity at the start of each player
///     turn.
/// </summary>
internal static class ForecastLog
{
    /// <summary>
    ///     The longest a forecast may hold up the end of a turn, which is one frame at 120 fps.
    /// </summary>
    private static readonly TimeSpan budget = TimeSpan.FromMilliseconds(8);

    private static PendingForecast? pending;

    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Attach()
    {
        CombatManager.Instance.PlayerEndedTurn += (player, _) => Guard(() => OnPlayerEndedTurn(player));
        CombatManager.Instance.TurnStarted += combat => Guard(() => OnTurnStarted(combat));
        CombatManager.Instance.PlayerActionsDisabledChanged += combat => Guard(() => OnPlayerActionsChanged(combat));
        CombatManager.Instance.CombatEnded += room => Guard(() => OnCombatEnded(room));
    }

    private static void Guard(Action handler)
    {
        // The game raises these events inside its turn loop, so nothing may escape a handler. A lost log
        // line doesn't switch the display off.
        if (!ModEntry.Failsafe.Tripped)
            ModEntry.Failsafe.Attempt(handler);
    }

    private static void OnPlayerEndedTurn(Player player)
    {
        // The game readies a dead player as the turn starts, before the last round's result is logged.
        if (player.Creature is not
            {
                IsAlive: true,
                CombatState:
                { } combat,
            })
            return;

        pending = null;

        if (ForecastDisplay.Layout is null)
            return;

        if (ForecastService.TryForecast(budget) is not
            { } forecast)
        {
            Log.Warn($"[VanillaPlusUI] No forecast for round {combat.RoundNumber}.");
            return;
        }

        // In co-op, the last player to end their turn sets the forecast that counts.
        List<Creature> creatures = combat.Creatures.ToList();
        pending = new PendingForecast(combat, combat.RoundNumber, forecast, creatures);
        Log.Info(
            $"[VanillaPlusUI] Forecast as round {combat.RoundNumber} ends (truncated {forecast.Truncated}):\n{Lines(creatures, c => $"{State(c)} -> {Describe(forecast, c)}")}"
        );
    }

    private static void OnTurnStarted(CombatState combat)
    {
        if (combat.CurrentSide != CombatSide.Player)
            return;

        LogResult(combat, _ => true);
#if DEBUG
        if (RunManager.Instance.DebugOnlyGetState() is
            { } run)
            DispatchParity.Check(run, combat);
#endif
    }

    private static void OnPlayerActionsChanged(CombatState combat)
    {
        // The game raises this as a won fight ends, before it revives dead players and relics heal the living ones.
        if (!CombatManager.Instance.IsInProgress)
            LogResult(combat, _ => true);
    }

    private static void OnCombatEnded(CombatRoom room)
    {
        // Still pending here after a loss, or a win while the local player could act. After a win, revives and relics
        // such as Burning Blood have already changed the players' HP.
        LogResult(room.CombatState, c => c.Side == CombatSide.Enemy || c.IsDead);
    }

    private static void LogResult(ICombatState combat, Func<Creature, bool> comparable)
    {
        if (pending is not
            { } round)
            return;

        pending = null;

        if (!ReferenceEquals(round.Combat, combat))
        {
            Log.Info($"[VanillaPlusUI] Round {round.Number} has no result, because its fight was abandoned.");
            return;
        }

        List<Creature> creatures = round.Creatures.Where(comparable).ToList();
        List<Creature> skipped = round.Creatures.Except(creatures).ToList();
        List<Creature> joined = combat.Creatures.Except(round.Creatures).ToList();
        double chance = Chance(round.Forecast, creatures);
        string verdict = (chance > 0d, joined.Count + skipped.Count > 0) switch
        {
            (false, _) => "MISMATCH, no forecast outcome fits every creature",
            (true, true) =>
                $"PARTIAL, the compared creatures fit at {chance:0.##%} but others joined or weren't compared",
            (true, false) => $"MATCH at {chance:0.##%}",
        };
        string scope = CombatManager.Instance.IsInProgress ? "" : " (HP only, because the fight ended)";
        IEnumerable<string> lines =
        [
            Lines(creatures, c => Compare(round.Forecast, c)),
            Lines(skipped, c => $"forecast {Describe(round.Forecast, c)}, not compared because the fight ended"),
            Lines(joined, c => $"{State(c)}, joined, not forecast"),
        ];
        Log.Info(
            $"[VanillaPlusUI] Result of round {round.Number}: {verdict}{scope}\n{string.Join("\n", lines.Where(l => l.Length > 0))}"
        );
    }

    private static string Compare(ForecastResult forecast, Creature creature)
    {
        double chance = Chance(forecast, [creature]);
        return chance > 0d
            ? $"{State(creature)}, match at {chance:P0}"
            : $"{State(creature)}, MISMATCH, forecast {Describe(forecast, creature)}";
    }

    /// <summary>
    ///     Returns the chance the forecast gave all the creatures' present HP and block together, in one
    ///     outcome. A dead creature's block doesn't count, nor does any block once the fight has ended,
    ///     because the forecast runs on to the next turn, where block clears.
    /// </summary>
    private static double Chance(ForecastResult forecast, IReadOnlyList<Creature> creatures)
    {
        return forecast.Outcomes.Where(b => creatures.All(c => Fits(b.Ledger, c))).Sum(b => b.Probability);
    }

    private static bool Fits(Ledger ledger, Creature creature)
    {
        CreatureState state = ledger[CreatureMap.IdOf(creature)];
        bool blockCounts = creature.IsAlive && CombatManager.Instance.IsInProgress;
        return state.Hp == creature.CurrentHp && (!blockCounts || state.Block == creature.Block);
    }

    private static string Describe(ForecastResult forecast, Creature creature)
    {
        CreatureId id = CreatureMap.IdOf(creature);
        return string.Join(
            " or ",
            forecast
                .Outcomes.GroupBy(b => (b.Ledger[id].Hp, b.Ledger[id].Block))
                .Select(g => $"{g.Key.Hp} HP {g.Key.Block} block ({g.Sum(b => b.Probability):P0})")
        );
    }

    private static string State(Creature creature)
    {
        return $"{creature.CurrentHp} HP {creature.Block} block";
    }

    private static string Lines(IEnumerable<Creature> creatures, Func<Creature, string> describe)
    {
        return string.Join("\n", creatures.Select(c => $"  {c.Name} #{c.CombatId}: {describe(c)}"));
    }

    private sealed record PendingForecast
        (ICombatState Combat, int Number, ForecastResult Forecast, IReadOnlyList<Creature> Creatures);
}

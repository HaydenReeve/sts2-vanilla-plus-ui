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

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Debug builds only: logs the forecast as the players' turn ends, then whether the game did what
///     it said. Also checks dispatch parity at the start of each player turn.
/// </summary>
internal static class ForecastLog
{
    private static PendingForecast? pending;

    [Conditional("DEBUG")]
    public static void Attach()
    {
        try
        {
            CombatManager.Instance.PlayerEndedTurn += (player, _) => Guard(() => OnPlayerEndedTurn(player));
            CombatManager.Instance.TurnStarted += combat => Guard(() => OnTurnStarted(combat));
            CombatManager.Instance.CombatEnded += room => Guard(() => OnCombatEnded(room));
        }
        catch (Exception ex)
        {
            Log.Warn($"[VanillaPlusUI] Couldn't attach the debug forecast log: {ex.Message}");
        }
    }

    private static void Guard(Action handler)
    {
        // The game raises these events inside its turn loop, so nothing may escape a handler.
        try
        {
            handler();
        }
        catch (Exception ex)
        {
            Log.Warn($"[VanillaPlusUI] The debug forecast log failed: {ex}");
        }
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

        if (ForecastService.TryForecast() is not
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
        if (RunManager.Instance.DebugOnlyGetState() is
            { } run)
            DispatchParity.Check(run, combat);
    }

    private static void OnCombatEnded(CombatRoom room)
    {
        // Relics such as Burning Blood have healed the living players by now, so their HP no longer shows the round.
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
        List<Creature> joined = combat.Creatures.Except(round.Creatures).ToList();
        double chance = Chance(round.Forecast, creatures);
        string verdict = (chance > 0d, joined.Count > 0) switch
        {
            (false, _) => "MISMATCH, no forecast outcome fits every creature",
            (true, true) => $"PARTIAL, the forecast creatures fit at {chance:0.##%} but others joined",
            (true, false) => $"MATCH at {chance:0.##%}",
        };
        IEnumerable<string> lines =
        [
            Lines(creatures, c => Compare(round.Forecast, c)),
            Lines(joined, c => $"{State(c)}, joined, not forecast"),
        ];
        Log.Info(
            $"[VanillaPlusUI] Result of round {round.Number}: {verdict}\n{string.Join("\n", lines.Where(l => l.Length > 0))}"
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
    ///     outcome. A dead creature's block doesn't count.
    /// </summary>
    private static double Chance(ForecastResult forecast, IReadOnlyList<Creature> creatures)
    {
        return forecast.Outcomes.Where(b => creatures.All(c => Fits(b.Ledger, c))).Sum(b => b.Probability);
    }

    private static bool Fits(Ledger ledger, Creature creature)
    {
        CreatureState state = ledger[CreatureMap.IdOf(creature)];
        return state.Hp == creature.CurrentHp && (creature.IsDead || state.Block == creature.Block);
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

using System;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Forecasts the rest of the round from the live combat. It reads the game and never changes it,
///     so the mod works when only one player in the party runs it. Call it on the main thread only.
/// </summary>
internal static class ForecastService
{
    private static readonly RoundStep[] round = Enum.GetValues<RoundStep>();

    private static CombatId? lastFailedCombat;

    /// <summary>
    ///     Returns the whole forecast at once, or <see langword="null"/> when <see cref="Start"/> does or
    ///     when a reader fails. It adds the effects of <paramref name="extra"/> to the round.
    /// </summary>
    public static ForecastResult? TryForecast(params IEffectReader[] extra)
    {
        try
        {
            ForecastRun? run = Start(extra);
            if (run is not null)
                Advance(run, TimeSpan.MaxValue);

            return run?.Result;
        }
        catch (Exception ex)
        {
            LogFailure(ex);
            return null;
        }
    }

    /// <summary>
    ///     Starts a forecast, or returns <see langword="null"/> off the main thread or outside the
    ///     players' turn, which includes the set-up before the first one. It throws when a reader fails.
    /// </summary>
    public static ForecastRun? Start(params IEffectReader[] extra)
    {
        if (!NGame.IsMainThread() || CombatManager.Instance.ShouldSkipCombatEffect)
            return null;

        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
        return me?.Creature.CombatState is
        {
            CurrentSide: CombatSide.Player,
        } combat
            ? WithPurityCheck(() => Start(me.RunState, combat, extra))
            : null;
    }

    /// <summary>
    ///     Works on <paramref name="run"/> within <paramref name="budget"/>, and returns whether it
    ///     finished. It throws when a reader fails.
    /// </summary>
    public static bool Advance(ForecastRun run, TimeSpan budget)
    {
        return WithPurityCheck(() => run.Advance(budget));
    }

    /// <summary>
    ///     Logs a failed forecast once per combat, because a failing reader fails on every forecast.
    /// </summary>
    public static void LogFailure(Exception ex)
    {
        CombatId? combatId = CombatManager.Instance.CurrentCombatId;
        if (combatId == lastFailedCombat)
            return;

        lastFailedCombat = combatId;
        Log.Warn($"[VanillaPlusUI] The forecast failed and shows as not previewed: {ex}");
    }

    private static ForecastRun Start(IRunState run, ICombatState combat, IEffectReader[] extra)
    {
        (Ledger ledger, CreatureMap map) = LedgerReader.Read(combat);
        ForecastRunner runner = new(
            new DamageResolver(new GameDamageStages(run, combat, map, new LedgerListeners(run, combat, ledger))),
            [
                new BlockClearReader(map), new PoisonReader(), new IntentReader(map), new DoomReader(),
                new DurationReader(map), .. extra,
            ],
            [new SlipperyReader(), new BufferReader()]
        );
        return runner.Start(ledger, round);
    }

    /// <summary>
    ///     In debug builds, confirms the forecast left the combat's synced state unchanged. The comparison
    ///     covers what the co-op checksum covers: HP, block, power amounts, RNG, card piles, orbs, and
    ///     relics. It does not cover power internal data or monster fields.
    /// </summary>
    private static T WithPurityCheck<T>(Func<T> forecast)
    {
#if DEBUG
        if (RunManager.Instance.DebugOnlyGetState() is not
            { } run)
            return forecast();

        byte[] before = SyncedState(run);
        T result = forecast();
        if (!before.AsSpan().SequenceEqual(SyncedState(run)))
            Log.Error("[VanillaPlusUI] The forecast changed the combat's synced state.");

        return result;
#else
        return forecast();
#endif
    }

#if DEBUG
    /// <summary>
    ///     Serialises the state the co-op checksum hashes, with a writer of our own so the game's is
    ///     untouched.
    /// </summary>
    private static byte[] SyncedState(IRunState run)
    {
        PacketWriter writer = new() { WarnOnGrow = false };
        writer.Write(NetFullCombatState.FromRun(run, null));
        writer.ZeroByteRemainder();
        return writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
    }
#endif
}

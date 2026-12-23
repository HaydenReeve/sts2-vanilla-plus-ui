using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Forecasts the rest of the round from the live combat. It reads the game and never changes it,
///     so the mod works when only one player in the party runs it. Call it on the main thread only.
/// </summary>
internal static class ForecastService
{
    private static readonly RoundStep[] round = Enum.GetValues<RoundStep>();

    /// <summary>
    ///     Returns the whole forecast at once, or <see langword="null"/> when <see cref="Start"/> does or
    ///     when it doesn't finish within <paramref name="budget"/>. It adds the effects of
    ///     <paramref name="extra"/> to the round, and throws when a reader fails.
    /// </summary>
    public static ForecastResult? TryForecast(TimeSpan budget, params IEffectReader[] extra)
    {
        ForecastRun? run = Start(extra);
        if (run is not null)
            Advance(run, budget);

        return run?.Result;
    }

    /// <summary>
    ///     Starts a forecast, or returns <see langword="null"/> off the main thread or outside the
    ///     players' turn, which includes the set-up before the first one. It throws when a reader fails.
    /// </summary>
    public static ForecastRun? Start(params IEffectReader[] extra)
    {
        return Start(null, extra);
    }

    /// <summary>
    ///     Starts a forecast as <see cref="Start(IEffectReader[])"/> does, which also writes the
    ///     <see cref="ForecastResult.Receipt"/> of <paramref name="hovered"/>. It works out what every
    ///     modifier did, so start one only for a creature the player looks at.
    /// </summary>
    public static ForecastRun? StartReceipt(CreatureId hovered, params IEffectReader[] extra)
    {
        return Start(hovered, extra);
    }

    private static ForecastRun? Start(CreatureId? hovered, IEffectReader[] extra)
    {
        if (!NGame.IsMainThread() || CombatManager.Instance.ShouldSkipCombatEffect)
            return null;

        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
        return me?.Creature.CombatState is
        {
            CurrentSide: CombatSide.Player,
        } combat
            ? WithPurityCheck(() => Start(me.RunState, combat, hovered, extra))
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

    private static ForecastRun Start(IRunState run, ICombatState combat, CreatureId? hovered, IEffectReader[] extra)
    {
        (Ledger ledger, CreatureMap map) = LedgerReader.Read(combat);
        LedgerListeners listeners = new(run, combat, ledger);
        IReadOnlyList<TurnLossCounter> counters = TurnLossCaps.Counters(map);
        GameTurnStages stages = new(combat, map, listeners);
        TurnReaders turns = new(combat, map, stages);
        GameDamageStages damage = new(map, listeners);
        ReceiptRecorder? recorder = hovered is
            { } creature
            ? new ReceiptRecorder(creature, damage, new ModifierReader(listeners, damage, stages))
            : null;
        ForecastRunner runner = new(
            new DamageResolver(recorder ?? (IDamageStages)damage),
            [
                new BlockClearReader(map, listeners), new PoisonReader(), new IntentReader(map, stages),
                .. turns.Effects, new DoomReader(), new DurationReader(map), .. counters, .. extra,
            ],
            // The counts go up before an effect that answers the same loss can deal more damage.
            [new SlipperyReader(), new BufferReader(), .. counters, .. turns.Reactions]
        );
        return runner.Start(ledger, Steps(combat), UnreadEffects.Find(combat), recorder);
    }

    /// <summary>
    ///     Returns the steps of the round. When a player takes another turn straight away, the enemies
    ///     have none. In co-op the other players then start no turn, so the forecast stops before it.
    /// </summary>
    private static IEnumerable<RoundStep> Steps(ICombatState combat)
    {
        List<AbstractModel> listeners = combat.IterateHookListeners().Where(LedgerListeners.IsFromGame).ToList();
        bool another = combat.Players.Any(p =>
            listeners.Any(l => l.ShouldTakeExtraTurnEarly(p) || l.ShouldTakeExtraTurn(p))
        );
        if (!another)
            return round;

        return combat.Players.Count == 1
            ? round.Where(s => s.IsTurnOf(Side.Player))
            : round.Where(s => s < RoundStep.EnemyTurnStartBefore);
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

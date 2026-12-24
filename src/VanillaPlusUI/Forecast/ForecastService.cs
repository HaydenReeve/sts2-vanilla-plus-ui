using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;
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
    ///     Returns the whole forecast at once, or <see langword="null"/> when
    ///     <see cref="Start(IEffectReader[])"/> does or when it doesn't finish within
    ///     <paramref name="budget"/>. It adds the effects of <paramref name="extra"/> to the round, and
    ///     throws when a reader fails.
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
        return Start(null, null, extra);
    }

    /// <summary>
    ///     Starts a forecast as if <paramref name="card"/> had been played on <paramref name="target"/>,
    ///     on the same terms as <see cref="Start(IEffectReader[])"/>. It also returns
    ///     <see langword="null"/> when the card can't be played, or needs a target and has several to
    ///     choose from. The run ends with no result when the card can't be read.
    /// </summary>
    public static ForecastRun? StartPreview(CardModel card, Creature? target)
    {
        List<Creature> targets = card.CombatState?.Creatures.Where(c => c.IsHittable && card.IsValidTarget(c)).ToList()
            ?? [];
        Creature? aim = targets is [var only] ? only : targets.Find(c => c == target);
        return card.CanPlayTargeting(aim) ? Start(card, aim, []) : null;
    }

    private static ForecastRun? Start(CardModel? card, Creature? target, IEffectReader[] extra)
    {
        if (!NGame.IsMainThread() || CombatManager.Instance.ShouldSkipCombatEffect)
            return null;

        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
        return me?.Creature.CombatState is
        {
            CurrentSide: CombatSide.Player,
        } combat
            ? WithPurityCheck(() => Start(me.RunState, combat, card, target, extra))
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
    ///     Starts a forecast of a fight in the players' turn, without looking at whose turn it is.
    /// </summary>
    public static ForecastRun Start(
        IRunState run,
        ICombatState combat,
        CardModel? card,
        Creature? target,
        IEffectReader[] extra
    )
    {
        (Ledger ledger, CreatureMap map) = LedgerReader.Read(combat);
        LedgerListeners listeners = new(run, combat, map, ledger);
        PlayedCard? played = card is null ? null : CardPlays.Read(card, target, run, combat);
        IReadOnlyList<TurnLossCounter> counters = TurnLossCaps.Counters(map);
        GameTurnStages stages = new(combat, map, listeners);

        if (played is not null)
        {
            GameCardStages modifiers = new(played.Card.Owner.Creature, played.Card, combat, map, listeners);
            extra = [.. extra, new CardReader(played.Play, modifiers, stages.FightContinues)];
        }

        FightCode code = new(combat, map, listeners, stages);
        TurnReaders turns = new(combat, map, stages, played);
        ReactionReader reactions = new(played?.Play.CardId, combat, map, code);
        ForecastRunner runner = new(
            new DamageResolver(new GameDamageStages(map, listeners, card)),
            [
                new BlockClearReader(map, listeners), new PoisonReader(), new IntentReader(map, stages, code),
                .. turns.Effects, new DurationReader(map), .. counters, reactions, .. extra,
            ],
            // The counts go up before an effect that answers the same loss can deal more damage.
            [
                new SlipperyReader(), new BufferReader(), .. counters, .. turns.Reactions, reactions,
                new DeathReader(played?.Play.CardId, run, combat, map, code, reactions),
            ]
        );
        return runner.Start(ledger, Steps(combat, card), UnreadEffects.Find(combat), !stages.HeldOpen);
    }

    /// <summary>
    ///     Returns the steps of the round. When a player takes another turn straight away, the enemies
    ///     have none. In co-op the other players then start no turn, so the forecast stops before it.
    /// </summary>
    private static IEnumerable<RoundStep> Steps(ICombatState combat, CardModel? played)
    {
        List<AbstractModel> listeners = combat.IterateHookListeners().Where(LedgerListeners.IsFromGame).ToList();
        bool another = combat.Players.Any(p =>
            TurnReaders.LosesHand(p, played)
            || listeners.Any(l => l is not PaelsEye && (l.ShouldTakeExtraTurnEarly(p) || l.ShouldTakeExtraTurn(p)))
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

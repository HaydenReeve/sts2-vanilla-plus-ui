using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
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
    /// <summary>
    ///     The cards that <see cref="Rehearse"/> has played this session.
    /// </summary>
    private static readonly HashSet<Type> rehearsed = new();

    /// <summary>
    ///     How long <see cref="Rehearse"/> works on the round after one card.
    /// </summary>
    private static readonly TimeSpan cardEffects = TimeSpan.FromMilliseconds(1);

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
    ///     Forecasts the fight for the first time within <paramref name="budget"/>, while its room loads,
    ///     and returns the round. It plays each card of the deck that this session hasn't seen, because
    ///     .NET gets the code for a new kind of effect ready the first time it runs.
    /// </summary>
    public static ForecastResult? Rehearse(TimeSpan budget)
    {
        long began = Stopwatch.GetTimestamp();
        ForecastResult? round = TryForecast(budget, new WarmUpReader());
        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());

        foreach (CardModel card in me?.PlayerCombatState?.AllCards ?? [])
        {
            TimeSpan left = budget - Stopwatch.GetElapsedTime(began);

            if (left > TimeSpan.Zero && rehearsed.Add(card.GetType()))
            {
                Creature? target = card.CombatState?.Creatures.FirstOrDefault(c => card.IsValidTarget(c));
                card.CanPlayTargeting(target);
                // What the card does comes first, and the rest of the round has been forecast above.
                if (Start(card, target, []) is
                    { } run)
                    Advance(run, cardEffects);
            }
        }

        return round;
    }

    /// <summary>
    ///     Starts a forecast with the receipt of the worst way the round can go for each creature, or
    ///     returns <see langword="null"/> off the main thread or outside the players' turn, which includes
    ///     the set-up before the first one. It throws when a reader fails.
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
    ///     Starts a forecast of a fight in the players' turn, without looking at whose turn it is. The
    ///     receipts tell the worst way the round can go when <paramref name="worst"/> is set, and the
    ///     likeliest otherwise.
    /// </summary>
    public static ForecastRun Start(
        IRunState run,
        ICombatState combat,
        CardModel? card,
        Creature? target,
        IEffectReader[] extra,
        bool worst = true
    )
    {
        OtherMods.Refresh(combat);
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
        PlayerTurns playerTurns = new(combat, card);
        TurnReaders turns = new(combat, map, stages, playerTurns, played);
        ReactionReader reactions = new(played?.Play.CardId, combat, map, listeners, code, playerTurns);
        PatchReader patches = new(combat, map, card);
        GameDamageStages damage = new(map, listeners, card);
        ReceiptRecorder recorder = new(
            ledger.Creatures.Select(c => c.Id).ToList(),
            damage,
            new ModifierReader(listeners, damage, stages),
            worst
        );
        ForecastRunner runner = new(
            new DamageResolver(recorder),
            [
                new BlockClearReader(map, listeners), new PoisonReader(), new IntentReader(map, stages, code),
                .. turns.Effects, new DurationReader(map), .. counters, reactions, .. extra,
            ],
            // The counts go up before an effect that answers the same loss can deal more damage.
            [
                new SlipperyReader(), new BufferReader(), .. counters, .. turns.Reactions, reactions,
                new DeathReader(played?.Play.CardId, run, combat, map, code, reactions), patches,
            ]
        );
        return runner.Start(
            ledger,
            playerTurns.Steps,
            Unread(patches.Find(reactions.Held)),
            !stages.HeldOpen,
            (step, id) => playerTurns.TakesPart(step, map[id]),
            recorder
        );

        IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> Unread(
            IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> changed
        )
        {
            IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> held = UnreadEffects.Find(combat, played);
            return changed.Count == 0
                ? held
                : ledger.Creatures.ToDictionary(
                    c => c.Id,
                    c => (IReadOnlyList<string>)
                    [
                        .. held.GetValueOrDefault(c.Id, []), .. changed.GetValueOrDefault(c.Id, []),
                    ]
                );
        }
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

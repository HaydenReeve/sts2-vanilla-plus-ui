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
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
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
        if (card.CombatState is not
            { } combat)
            return null;

        KnownAnswers.MakeSure(combat);
        (bool canPlay, Creature? aim) = KnownAnswers.Keep(combat, (nameof(Aim), card, target), Aim);
        return canPlay ? Start(card, aim, []) : null;

        (bool, Creature?) Aim()
        {
            // Every listener has a say in whether a creature can be hit, so that comes second.
            List<Creature> targets = combat
                .Creatures.Where(c => card.IsValidTarget(c) && CardPlays.CanBeHit(c, combat))
                .ToList();
            Creature? found = targets is [var only] ? only : targets.Find(c => c == target);
            return (card.CanPlayTargeting(found), found);
        }
    }

    /// <summary>
    ///     Starts a forecast as if <paramref name="card"/> had been played on <paramref name="target"/>,
    ///     whether it can be or not.
    /// </summary>
    public static ForecastRun? Start(CardModel card, Creature? target)
    {
        return Start(card, target, []);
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
    ///     Logs <paramref name="fault"/>, which ended a forecast, and returns what stands for it: a round
    ///     that leaves everyone in doubt, or a refusal of the card when it was <paramref name="ofCard"/>.
    /// </summary>
    public static ForecastRun StandIn(Exception fault, bool ofCard)
    {
        ICombatState combat = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState())!.Creature.CombatState!;
        ForecastLog.Contain(fault, combat);
        return ofCard
            ? ForecastRun.Refuse(ForecastRun.FAULT)
            : ForecastRun.Doubt(LedgerReader.Read(combat).Ledger, ForecastRun.FAULT);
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
    ///     Starts a forecast of a fight in the players' turn, without looking at whose turn it is, or
    ///     returns <see langword="null"/> while <paramref name="card"/> is being read in the background.
    /// </summary>
    public static ForecastRun? Start(
        IRunState run,
        ICombatState combat,
        CardModel? card,
        Creature? target,
        IEffectReader[] extra
    )
    {
        OtherMods.Refresh(combat);
        KnownAnswers.MakeSure(combat);
        PlayedCard? played = card is null
            ? null
            : KnownAnswers.Keep(
                combat,
                (nameof(CardPlays), card, target),
                () => CardPlays.Read(card, target, combat)
            );
        if (card is not null && played is null)
            return null;

        // The rest of the round doesn't matter to a card that can't be read.
        if (played is
            {
                Play.Steps: null,
            })
            return ForecastRun.Refuse(played.Play.CardId);

        // A start that was thrown away may have left a reason that no longer counts.
        if (played is not null)
            ForecastLog.ReadsCard();

        (Ledger ledger, CreatureMap map) = KnownAnswers.Keep(
            combat,
            nameof(LedgerReader),
            () => LedgerReader.Read(combat)
        );
        LedgerListeners listeners = KnownAnswers.Keep(
            combat,
            nameof(LedgerListeners),
            () => new LedgerListeners(run, combat, map, ledger)
        );
        IReadOnlyList<TurnLossCounter> counters = TurnLossCaps.Counters(map);
        GameTurnStages stages = new(combat, map, listeners);

        PlayerTurns playerTurns = new(combat, card);
        FightCode code = new(combat, map, listeners, stages, playerTurns)
        {
            InDoubt = (played?.InDoubt ?? Trace.Empty).Memory,
        };
        ReactionReader reactions = new(played?.Play.CardId, combat, map, listeners, code, playerTurns);
        OrbEffects orbs = new(
            new GameOrbStages(played?.Play.CardId, map, listeners, code, reactions),
            new TurnEffects(stages),
            PowerKeys.Of<HibernatePower>()
        );
        code.Orbs = orbs;
        TurnReaders turns = new(combat, map, stages, playerTurns, reactions, orbs, played);
        PatchReader patches = new(combat, map, played);
        if (played is not null)
        {
            GameCardStages modifiers = new(played.Card, combat, map, listeners);
            extra = [.. extra, new CardReader(played.Play, modifiers, stages.FightContinues, orbs)];
        }

        Action<Exception> contain = ex => ForecastLog.Contain(ex, combat);
        GameDamageStages damage = new(map, listeners, card);
        ReceiptRecorder recorder = new(
            ledger.Creatures.Select(c => c.Id).ToList(),
            damage,
            new ModifierReader(listeners, damage, stages),
            contain
        );
        ForecastRunner runner = new(
            new DamageResolver(recorder),
            [
                new BlockClearReader(map, listeners), new IntentReader(map, stages, code), .. turns.Effects,
                .. counters, reactions, .. extra,
            ],
            // The counts go up before an effect that answers the same loss can deal more damage.
            [
                new SlipperyReader(), new BufferReader(), new NewDebuffReader(), .. counters, .. turns.Reactions,
                reactions, new DeathReader(played?.Play.CardId, run, combat, map, code, reactions), patches,
            ]
        )
        {
            OnFault = contain, TakesOver = new RelayReader(combat, map, listeners, playerTurns).Take,
        };
        ForecastRun forecast = runner.Start(
            ledger,
            playerTurns.Steps,
            KnownAnswers.Keep(combat, (nameof(Unread), card, target), Unread),
            !stages.HeldOpen,
            (step, id) => playerTurns.TakesPart(step, map[id]),
            recorder
        );
        if (played is not null)
        {
            forecast.RandomHits = RandomHits.Of(
                played.Play.Steps,
                ledger.Alive(Side.Enemy).Count(),
                hit => damage.DamageWithoutTarget(hit, played.Card.Owner.Creature, ledger)
            );
        }

        return forecast;

        IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> Unread()
        {
            IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> changed = KnownAnswers.Keep(
                combat,
                nameof(PatchReader),
                () => patches.Find(reactions.Held)
            );
            IReadOnlyDictionary<CreatureId, IReadOnlyList<string>> held
                = UnreadEffects.Find(combat, playerTurns.Again, played);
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

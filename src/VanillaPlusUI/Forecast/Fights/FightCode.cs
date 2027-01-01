using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Turns the game's own code for a monster's move, or for a model's answer to a change, into
///     effects of the forecast.
/// </summary>
internal sealed class FightCode
{
    private static readonly AccessTools.FieldRef<MoveState, Func<IReadOnlyList<Creature>, Task>> onPerform
        = AccessTools.FieldRefAccess<MoveState, Func<IReadOnlyList<Creature>, Task>>("_onPerform");

    private readonly ICombatState combat;
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    /// <summary>
    ///     What each move and each answer has been read to do after the same notes, with what it was given
    ///     and what it asked about the round. Most branches give the same, and so do most cards.
    /// </summary>
    private readonly Dictionary<(MethodBase, AbstractModel, RoundStep, Creature?, bool?, KnownAnswers.Values),
        List<(object?[] Given, FightVocabulary Asked, Trace? Trace)>> known;

    /// <summary>
    ///     What <see cref="Notes"/> has read of each creature with the powers and notes it has by then. Few
    ///     creatures have any notes, and the code of everything that answers something asks for them.
    /// </summary>
    private readonly Dictionary<(CreatureId, ImmutableSortedDictionary<string, int>),
        IReadOnlyList<KeyValuePair<(object, object), object?>>> noted = new();

    private readonly ITurnStages stages;
    private readonly PlayerTurns turns;

    /// <summary>
    ///     Plays out the commands for orbs that the code gives. Those ask back what answers them, so this
    ///     comes once the readers are there.
    /// </summary>
    public OrbEffects? Orbs { get; set; }

    /// <summary>
    ///     Plays the cards that the code plays by itself. This is <see langword="null"/> while a card is
    ///     previewed, because that one would change what the other meets, and everyone is in doubt.
    /// </summary>
    public AutoPlays? AutoPlays { get; set; }

    /// <summary>
    ///     What a card that has been played may have written down by the time something answers it or the
    ///     round goes on. See <see cref="PlayedCard.InDoubt"/>.
    /// </summary>
    public ImmutableDictionary<(object Holder, object Name), object?> InDoubt { get; set; } = Trace.Empty.Memory;

    /// <summary>
    ///     Creates a reader of the code in one fight.
    /// </summary>
    public FightCode(
        ICombatState combat,
        CreatureMap map,
        LedgerListeners listeners,
        ITurnStages stages,
        PlayerTurns turns
    )
    {
        this.turns = turns;
        this.combat = combat;
        this.map = map;
        this.listeners = listeners;
        this.stages = stages;
        // The code can ask which turn it is, and another one straight away numbers them its own way.
        known = turns.Again
            ? []
            : KnownAnswers.Keep(
                combat,
                nameof(FightCode),
                () => new Dictionary<(MethodBase, AbstractModel, RoundStep, Creature?, bool?, KnownAnswers.Values),
                    List<(object?[], FightVocabulary, Trace?)>>()
            );
    }

    /// <summary>
    ///     Returns the code that runs when a monster takes the move <paramref name="state"/>.
    /// </summary>
    public static Lambda Of(MoveState state)
    {
        return new Lambda(onPerform(state).Target, onPerform(state).Method);
    }

    /// <summary>
    ///     Returns what <paramref name="monster"/> does in <paramref name="move"/>, or
    ///     <see langword="null"/> when that can't be read. <paramref name="attack"/> turns each attack in
    ///     its code into the hits that come of it.
    /// </summary>
    public IReadOnlyList<ForecastEffect>? Perform(
        Creature monster,
        Lambda move,
        Func<MoveAttack, IEnumerable<ForecastEffect>> attack,
        Ledger ledger
    )
    {
        object?[] targets = combat.PlayerCreatures.ToArray<object?>();
        object?[] values = move.Method.IsStatic ? [targets] : [move.Target, targets];
        ImmutableDictionary<(object, object), object?> notes = Notes(ledger);
        (_, Trace? trace) = Follow(
            monster.Monster!,
            RoundStep.EnemyActions,
            move.Method,
            values,
            notes,
            ledger
        );
        return trace is null ? null : Effects(trace, monster.Monster!, attack, RoundStep.EnemyActions, notes, ledger);
    }

    /// <summary>
    ///     Returns what <paramref name="listener"/> does when the game calls its <paramref name="hook"/>
    ///     at <paramref name="step"/>, or what <paramref name="unread"/> does when that can't be read.
    ///     <paramref name="arguments"/> gives the values of the hook's parameters by name, and the rest
    ///     are unknown. Once chance has decided on a creature, that is <paramref name="picked"/>.
    /// </summary>
    public IReadOnlyList<ForecastEffect> React(
        AbstractModel listener,
        string hook,
        RoundStep step,
        IReadOnlyDictionary<string, object?> arguments,
        Ledger ledger,
        Func<Ledger, IReadOnlyList<ForecastEffect>> unread,
        Creature? picked = null
    )
    {
        MethodInfo method = ModelCode.HookOf(listener.GetType(), hook);
        IEnumerable<object?> values = method
            .GetParameters()
            .Select(p => arguments.GetValueOrDefault(p.Name!, CodeTracer.Unknown));
        ImmutableDictionary<(object, object), object?> held = Notes(ledger);
        ImmutableDictionary<(object, object), object?> notes = held;
        bool plays = step == RoundStep.CardPlay;
        bool isFollowed = UnreadEffects.MayFollow(listener.GetType());
        if (plays)
            notes = notes.SetItems(InDoubt);
        // Only this says that the card may have changed what the relic goes by.
        else if (isFollowed && !InDoubt.IsEmpty)
            notes = InDoubt.SetItems(notes);

        object?[] given = [listener, .. values];
        (FightVocabulary vocabulary, Trace? trace) = Follow(listener, step, method, given, notes, ledger, picked);

        // The code is read again for each creature, a step at a time.
        if (picked is null && vocabulary.Choices.Count > 0)
        {
            return
            [
                new RandomChoice(
                    _ => vocabulary.Choices,
                    c => [new Deferred(l => React(listener, hook, step, arguments, l, unread, map[c]))]
                ),
            ];
        }

        if (trace is not null)
            return Do(trace, ledger);

        if (plays
            || vocabulary.Asked is not
                { } asked)
            return unread(ledger);

        // The round picks a side only once the hits have landed, so both have to be known before that.
        (FightVocabulary alive, Trace? living) = Follow(listener, step, method, given, notes, ledger, picked, true);
        (FightVocabulary dead, Trace? dying) = Follow(listener, step, method, given, notes, ledger, picked, false);
        if (living is null || dying is null)
            return unread(ledger);

        return
        [
            .. Do(living with { Steps = living.Steps.GetRange(0, asked.Steps), Memory = notes }, ledger),
            new Deferred(l => l[asked.Creature].IsAlive ? DoRest(alive, living, l) : DoRest(dead, dying, l)),
        ];

        // What answers the hits can change what the code goes by after them.
        IReadOnlyList<ForecastEffect> DoRest(FightVocabulary side, Trace whole, Ledger now)
        {
            ImmutableDictionary<(object, object), object?> after = Notes(now);
            return side.StillHolds(now) && after.Count == held.Count && after.All(held.Contains)
                ? Do(whole with { Steps = whole.Steps.RemoveRange(0, asked.Steps) }, now)
                : unread(now);
        }

        IReadOnlyList<ForecastEffect> Do(Trace part, Ledger now)
        {
            part = LeaveOwnData(part, listener, step);
            bool forgets = (plays || isFollowed) && Forgets(part, notes);
            if (part.Steps.Any(s => s is MoveAttack)
                || (plays ? forgets || GivesUnread(part) : isFollowed && GivesOthers(part, listener, step)))
                return unread(now);

            IReadOnlyList<ForecastEffect> effects = Effects(part, listener, _ => [], step, notes, now);
            // What it does now is known, and what it goes by later isn't. That reaches nobody who dies of it now.
            if (!plays)
                return forgets ? [.. effects, new Deferred(l => unread(l).Where(e => IsLeft(e, l)).ToList())] : effects;

            // The round marks who such a change reaches, and a card has a preview only without one.
            return effects.Any(e => e is LeaveOut or ChangePower
                {
                    PowerId: FightVocabulary.UNKNOWN_BLOCK,
                }
            )
                ? unread(now)
                : effects;
        }
    }

    /// <summary>
    ///     Returns <paramref name="trace"/> without what <paramref name="listener"/> has written in the data
    ///     that is its alone. Its later hooks read that as <see cref="InDoubt"/>, and none of them may ask
    ///     for it again in the round.
    /// </summary>
    private Trace LeaveOwnData(Trace trace, AbstractModel listener, RoundStep step)
    {
        if (step == RoundStep.CardPlay
            || !UnreadEffects.MayFollow(listener.GetType())
            || listener is not PowerModel power
            || LedgerListeners.DataOf(power) is not
                { } data
            || ModelCode.HasStages(power.GetType()))
            return trace;

        InDoubt = InDoubt.SetItems(Trace.Empty.Or(trace).Memory.Where(m => m.Key.Holder == data));
        return trace with { Memory = trace.Memory.RemoveRange(trace.Memory.Keys.Where(k => k.Holder == data)) };
    }

    private static bool IsLeft(ForecastEffect effect, Ledger ledger)
    {
        return effect is not LeaveOut mark || ledger[mark.Target].IsAlive;
    }

    /// <summary>
    ///     Whether <paramref name="trace"/> writes down something, on top of <paramref name="notes"/>,
    ///     that the ledger has no place for. What is in doubt already stays so for whoever reads it next.
    /// </summary>
    private static bool Forgets(Trace trace, ImmutableDictionary<(object, object), object?> notes)
    {
        return trace.Memory.Any(m => !((notes.TryGetValue(m.Key, out object? was)
                    || notes.TryGetValue((CodeTracer.Anything, m.Key.Name), out was))
                && (was == CodeTracer.Unknown || Equals(was, m.Value)))
            && !(m is
                {
                    Key.Holder: AbstractModel model, Value: int,
                }
                && HolderOf(model) is not null)
        );
    }

    /// <summary>
    ///     Whether <paramref name="trace"/> gives a power that the forecast can't follow to the end of the
    ///     round.
    /// </summary>
    private bool GivesUnread(Trace trace)
    {
        return trace
            .Steps.OfType<CardPower>()
            .Any(p => p.Target is not CardTarget.One one
                || !ModelCode.CanForecast(PowerKeys.ModelOf(p.PowerId), map[one.Id])
            );
    }

    /// <summary>
    ///     Whether <paramref name="trace"/> of <paramref name="listener"/> changes any power but its own
    ///     stacks while the enemies' turn is still to come. The rest of the round asks its code for those.
    /// </summary>
    private static bool GivesOthers(Trace trace, AbstractModel listener, RoundStep step)
    {
        return UnreadEffects.MayGive(listener.GetType(), step)
            && trace.Steps.Any(s => s switch
                {
                    CardPower given => given.Target is not CardTarget.One one || !IsOwn(given.PowerId, one.Id),
                    ChangePower changed => !PowerKeys.IsNote(changed.PowerId)
                        && !IsOwn(changed.PowerId, changed.Target),
                    _ => false,
                }
            );

        bool IsOwn(string power, CreatureId target)
        {
            return listener is PowerModel
                {
                    InstanceType: PowerInstanceType.None,
                } own
                && power == PowerKeys.Of(own)
                && target == CreatureMap.IdOf(own.Owner);
        }
    }

    /// <summary>
    ///     Returns what <paramref name="listener"/> answers when the game asks its <paramref name="hook"/>
    ///     about <paramref name="given"/> at <paramref name="step"/>, or <see langword="null"/> when that
    ///     can't be read. A yes is 1, and a no is 0.
    /// </summary>
    public object? Ask(
        AbstractModel listener,
        string hook,
        IReadOnlyList<object?> given,
        RoundStep step,
        Ledger ledger
    )
    {
        MethodInfo method = ModelCode.HookOf(listener.GetType(), hook);
        return Follow(listener, step, method, [listener, .. given], Notes(ledger), ledger).Trace?.Result;
    }

    /// <summary>
    ///     Follows <paramref name="method"/> of <paramref name="model"/>, or returns what it did the last
    ///     time that it was given the same after the same <paramref name="notes"/>, and the round gave it
    ///     the same answers. It follows a card's own play every time, because that finds out why the card
    ///     has no preview, which the log says.
    /// </summary>
    private (FightVocabulary Asked, Trace? Trace) Follow(
        AbstractModel model,
        RoundStep step,
        MethodBase method,
        object?[] values,
        ImmutableDictionary<(object, object), object?> notes,
        Ledger ledger,
        Creature? picked = null,
        bool? lives = null
    )
    {
        Trace from = Trace.Empty with { Memory = notes };
        (MethodBase, AbstractModel, RoundStep, Creature?, bool?, KnownAnswers.Values) question
            = (method, model, step, picked, lives, KnownAnswers.Values.Of(from));
        List<(object?[] Given, FightVocabulary Asked, Trace? Trace)>? before = null;

        if (step != RoundStep.CardPlay && !known.TryGetValue(question, out before))
            known[question] = before = [];

        foreach ((object?[] given, FightVocabulary asked, Trace? found) in before ?? [])
        {
            if (AreAllSame(given, values) && asked.Holds(ledger))
                return (asked, found);
        }

        FightVocabulary vocabulary = new(combat, ledger, listeners, turns, step, model)
        {
            Picked = picked, Lives = lives, IsGone = method.Name == nameof(PowerModel.AfterRemoved),
            IsAnswer = method.IsVirtual && !ModelCode.SaysSide(method),
        };
        CodeTracer tracer = new(vocabulary);
        Trace? trace = ModelCode.Follow(tracer, method, values, from);
        if (trace is null && step != RoundStep.CardPlay && (lives is not null || vocabulary.Asked is null))
            ForecastLog.Acts(model, method, tracer.Stopped);

        before?.Add((values, vocabulary, trace));
        return (vocabulary, trace);
    }

    /// <summary>
    ///     Whether both hold the same values. A side of the fight is a new list each time.
    /// </summary>
    private static bool AreAllSame(object?[] ones, object?[] others)
    {
        for (int i = 0; i < ones.Length; i++)
        {
            if (!Reads.AreSame(ones[i], others[i])
                && !(ones[i] is object?[] some && others[i] is object?[] same && Reads.AreAllSame(some, same)))
                return false;
        }

        return true;
    }

    private IReadOnlyList<ForecastEffect> Effects(
        Trace trace,
        AbstractModel model,
        Func<MoveAttack, IEnumerable<ForecastEffect>> attack,
        RoundStep at,
        ImmutableDictionary<(object, object), object?> notes,
        Ledger ledger
    )
    {
        GameCardStages modifiers = new(null, combat, map, listeners);
        return [.. trace.Steps.SelectMany(ToEffects), .. NewNotes(trace, notes, ledger)];

        IEnumerable<ForecastEffect> ToEffects(object step)
        {
            return step switch
            {
                MoveAttack hits => attack(hits),
                OrbCommand command => [Orbs!.Do(command, at)],
                CardAgain card =>
                [
                    new Deferred(l => AutoPlays?.Play(card, model, l) ?? AutoPlays.InDoubt(model, l)),
                ],
                CardStep
                {
                    Target: CardTarget.One
                    {
                        Id: var target,
                    },
                } given => [CardReader.Give(given, target, model.Id.ToString(), modifiers, stages.FightContinues)],
                // The game passes over the dead.
                Hit hit =>
                [
                    new Deferred(l =>
                        [new Hit(hit.Requests.Where(r => l[r.Target].IsAlive && IsAbleToDeal(r, l)).ToList())]
                    ),
                ],
                // One that dies partway through has left, but one that starts out dead comes back.
                Heal heal => [heal with { Revives = !ledger[heal.Target].IsAlive }],
                _ => [(ForecastEffect)step],
            };
        }
    }

    /// <summary>
    ///     Whether the dealer that <paramref name="request"/> names, if any, still has HP. The game lets
    ///     the dead deal no damage.
    /// </summary>
    private static bool IsAbleToDeal(DamageRequest request, Ledger ledger)
    {
        return request.Dealer is not
                { } dealer
            || ledger[dealer].Hp > 0;
    }

    /// <summary>
    ///     Returns what the round has changed in the fields that models keep to themselves, such as which
    ///     way a surrounded player faces, or whether a relic has acted this turn.
    /// </summary>
    private ImmutableDictionary<(object, object), object?> Notes(Ledger ledger)
    {
        ImmutableDictionary<(object, object), object?> notes = Trace.Empty.Memory;

        foreach (CreatureState state in ledger.Creatures)
        {
            if (!noted.TryGetValue(
                    (state.Id, state.Powers),
                    out IReadOnlyList<KeyValuePair<(object, object), object?>>? found
                ))
                noted[(state.Id, state.Powers)] = found = NotesOf(state);

            if (found.Count > 0)
                notes = notes.SetItems(found);
        }

        return notes;
    }

    private IReadOnlyList<KeyValuePair<(object, object), object?>> NotesOf(CreatureState state)
    {
        return state.Powers.Keys.Any(PowerKeys.IsNote)
            ? ModelsOf(map[state.Id])
                .SelectMany(m => LedgerListeners
                    .NotesOn(m, state)
                    .Select(n => KeyValuePair.Create<(object, object), object?>((m, n.Field), n.Value))
                )
                .ToList()
            : [];
    }

    /// <summary>
    ///     Returns the changes to those fields in <paramref name="trace"/>, which began with
    ///     <paramref name="notes"/>, for the ledger to hold how far each has moved. One the modifiers read
    ///     must be known, and the game only gives them what a power has written down.
    /// </summary>
    private static IEnumerable<ForecastEffect> NewNotes(
        Trace trace,
        ImmutableDictionary<(object, object), object?> notes,
        Ledger ledger
    )
    {
        foreach (((object holder, object name), object? value) in trace.Memory)
        {
            if ((notes.TryGetValue((holder, name), out object? was) && Equals(was, value))
                || holder is not AbstractModel model
                || name is not FieldInfo field
                || HolderOf(model) is not
                    { } creature)
                continue;

            CreatureId id = CreatureMap.IdOf(creature);
            string note = PowerKeys.Note(model, field.Name);
            bool isAsked = ModelCode.LookupsOf(model.GetType()).Contains(field);

            if (value is int now
                && !(isAsked && UnreadEffects.MayFollow(model.GetType()))
                && Whole(field.GetValue(model)) is
                    { } live)
            {
                int change = now - live - ledger[id].PowerAmount(note);
                if (change != 0)
                    yield return new ChangePower(id, note, change);
            }
            else if (isAsked)
                yield return new LeaveOut(id, model.Id.ToString());
        }

        static int? Whole(object? live)
        {
            return live is bool or int or Enum ? Convert.ToInt32(live) : null;
        }
    }

    private static IEnumerable<AbstractModel> ModelsOf(Creature creature)
    {
        return creature
            .Powers.Concat<AbstractModel>(creature.Player?.Relics ?? [])
            .Concat(
                creature.Monster is
                    { } monster
                    ? [monster]
                    : []
            );
    }

    /// <summary>
    ///     Returns the creature that <paramref name="model"/> acts for, or <see langword="null"/> when it
    ///     acts for none.
    /// </summary>
    public static Creature? HolderOf(AbstractModel model)
    {
        return model switch
        {
            PowerModel power => LedgerListeners.OwnerOf(power),
            MonsterModel monster => monster.Creature,
            RelicModel relic => relic.Owner.Creature,
            CardModel card => card.Owner.Creature,
            OrbModel orb => orb.Owner.Creature,
            PotionModel potion => potion.Owner.Creature,
            _ => null,
        };
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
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
    ///     What each move has been read to do, with what it asked about the round. Most branches give a
    ///     move the same answers.
    /// </summary>
    private readonly Dictionary<Lambda, List<(FightVocabulary Asked, Trace? Trace)>> moves = new();

    private readonly ITurnStages stages;
    private readonly PlayerTurns turns;

    /// <summary>
    ///     Plays out the commands for orbs that the code gives. Those ask back what answers them, so this
    ///     comes once the readers are there.
    /// </summary>
    public OrbEffects? Orbs { get; set; }

    /// <summary>
    ///     What the card being previewed may have written down by the time something answers it. See
    ///     <see cref="PlayedCard.InDoubt"/>.
    /// </summary>
    public ImmutableDictionary<(object Holder, object Name), object?> InDoubt { get; init; } = Trace.Empty.Memory;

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
        ImmutableDictionary<(object, object), object?> notes = Notes(ledger);

        if (!moves.TryGetValue(move, out List<(FightVocabulary Asked, Trace? Trace)>? known))
            moves[move] = known = [];

        int same = notes.Count > 0 ? -1 : known.FindIndex(k => k.Asked.Holds(ledger));
        Trace? trace;

        if (same >= 0)
            trace = known[same].Trace;
        else
        {
            object?[] targets = combat.PlayerCreatures.ToArray<object?>();
            object?[] values = move.Method.IsStatic ? [targets] : [move.Target, targets];
            FightVocabulary asked = new(combat, ledger, listeners, turns, RoundStep.EnemyActions, monster.Monster!);
            trace = Follow(asked, move.Method, values, notes);
            if (notes.Count == 0)
                known.Add((asked, trace));
        }

        return trace is null ? null : Effects(trace, monster.Monster!, attack, RoundStep.EnemyActions, ledger);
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
        FightVocabulary vocabulary = new(combat, ledger, listeners, turns, step, listener) { Picked = picked };
        ImmutableDictionary<(object, object), object?> notes = Notes(ledger);
        bool plays = step == RoundStep.CardPlay;
        if (plays)
            notes = notes.SetItems(InDoubt);

        Trace? trace = Follow(vocabulary, method, [listener, .. values], notes);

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

        if (trace is null || (plays && (Forgets(trace, notes) || GivesUnread(trace))))
            return unread(ledger);

        IReadOnlyList<ForecastEffect> effects = Effects(trace, listener, _ => [], step, ledger);
        // The round marks who such a change reaches, and a card has a preview only without one.
        return plays
            && effects.Any(e => e is LeaveOut or ChangePower
                {
                    PowerId: FightVocabulary.UNKNOWN_BLOCK,
                }
            )
                ? unread(ledger)
                : effects;
    }

    /// <summary>
    ///     Whether <paramref name="trace"/> writes down something, on top of <paramref name="notes"/>,
    ///     that the ledger has no place for.
    /// </summary>
    private static bool Forgets(Trace trace, ImmutableDictionary<(object, object), object?> notes)
    {
        return trace.Memory.Any(m => !(notes.TryGetValue(m.Key, out object? was) && Equals(was, m.Value))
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
        FightVocabulary vocabulary = new(combat, ledger, listeners, turns, step, listener);
        return Follow(vocabulary, method, [listener, .. given], Notes(ledger))?.Result;
    }

    private static Trace? Follow(
        FightVocabulary vocabulary,
        MethodBase method,
        IReadOnlyList<object?> values,
        ImmutableDictionary<(object, object), object?> notes
    )
    {
        return ModelCode.Follow(new CodeTracer(vocabulary), method, values, Trace.Empty with { Memory = notes });
    }

    private IReadOnlyList<ForecastEffect> Effects(
        Trace trace,
        AbstractModel model,
        Func<MoveAttack, IEnumerable<ForecastEffect>> attack,
        RoundStep at,
        Ledger ledger
    )
    {
        GameCardStages modifiers = new(null, combat, map, listeners);
        return [.. trace.Steps.SelectMany(ToEffects), .. NewNotes(trace, ledger)];

        IEnumerable<ForecastEffect> ToEffects(object step)
        {
            return step switch
            {
                MoveAttack hits => attack(hits),
                OrbCommand command => [Orbs!.Do(command, at)],
                CardStep
                {
                    Target: CardTarget.One
                    {
                        Id: var target,
                    },
                } given => [CardReader.Give(given, target, model.Id.ToString(), modifiers, stages.FightContinues)],
                // The game passes over the dead.
                Hit hit => [new Deferred(l => [new Hit(hit.Requests.Where(r => l[r.Target].IsAlive).ToList())])],
                // One that dies partway through has left, but one that starts out dead comes back.
                Heal heal => [heal with { Revives = !ledger[heal.Target].IsAlive }],
                _ => [(ForecastEffect)step],
            };
        }
    }

    /// <summary>
    ///     Returns what the round has changed in the fields that models keep to themselves, such as which
    ///     way a surrounded player faces, or whether a relic has acted this turn.
    /// </summary>
    private ImmutableDictionary<(object, object), object?> Notes(Ledger ledger)
    {
        return Trace.Empty.Memory.SetItems(
            from state in ledger.Creatures
            where state.Powers.Keys.Any(PowerKeys.IsNote)
            from model in ModelsOf(map[state.Id])
            from note in LedgerListeners.NotesOn(model, state)
            select KeyValuePair.Create<(object, object), object?>((model, note.Field), note.Value)
        );
    }

    /// <summary>
    ///     Returns the changes to those fields in <paramref name="trace"/>, for the ledger to hold how far
    ///     each has moved. One the modifiers read must be known.
    /// </summary>
    private static IEnumerable<ForecastEffect> NewNotes(Trace trace, Ledger ledger)
    {
        foreach (((object holder, object name), object? value) in trace.Memory)
        {
            if (holder is not AbstractModel model
                || name is not FieldInfo field
                || HolderOf(model) is not
                    { } creature)
                continue;

            CreatureId id = CreatureMap.IdOf(creature);
            string note = PowerKeys.Note(model, field.Name);

            if (value is int now
                && Whole(field.GetValue(model)) is
                    { } live)
            {
                int change = now - live - ledger[id].PowerAmount(note);
                if (change != 0)
                    yield return new ChangePower(id, note, change);
            }
            else if (ModelCode.LookupsOf(model.GetType()).Contains(field))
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

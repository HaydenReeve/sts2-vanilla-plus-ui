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

    public FightCode(ICombatState combat, CreatureMap map, LedgerListeners listeners, ITurnStages stages)
    {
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
            FightVocabulary asked = new(combat, ledger, listeners, CombatSide.Enemy, monster.Monster!);
            trace = Follow(asked, move.Method, values, notes);
            if (notes.Count == 0)
                known.Add((asked, trace));
        }

        return trace is null ? null : Effects(trace, monster.Monster!, monster, attack, ledger);
    }

    /// <summary>
    ///     Returns what <paramref name="listener"/> does when the game calls its <paramref name="hook"/>
    ///     in the turn of <paramref name="side"/>, or <see langword="null"/> when that can't be read.
    ///     <paramref name="arguments"/> gives the values of the hook's parameters by name, and the rest
    ///     are unknown.
    /// </summary>
    public IReadOnlyList<ForecastEffect>? React(
        AbstractModel listener,
        string hook,
        Creature holder,
        CombatSide side,
        IReadOnlyDictionary<string, object?> arguments,
        Ledger ledger
    )
    {
        MethodInfo method = ModelCode.HookOf(listener.GetType(), hook);
        IEnumerable<object?> values = method
            .GetParameters()
            .Select(p => arguments.GetValueOrDefault(p.Name!, CodeTracer.Unknown));
        FightVocabulary vocabulary = new(combat, ledger, listeners, side, listener);
        return Follow(vocabulary, method, [listener, .. values], Notes(ledger)) is
            { } trace
            ? Effects(trace, listener, holder, _ => [], ledger)
            : null;
    }

    /// <summary>
    ///     Returns what <paramref name="listener"/> answers when the game asks its <paramref name="hook"/>
    ///     about <paramref name="creature"/> in the turn of <paramref name="side"/>, or
    ///     <see langword="null"/> when that can't be read.
    /// </summary>
    public bool? Ask(AbstractModel listener, string hook, Creature creature, CombatSide side, Ledger ledger)
    {
        MethodInfo method = ModelCode.HookOf(listener.GetType(), hook);
        FightVocabulary vocabulary = new(combat, ledger, listeners, side, listener);
        return Follow(vocabulary, method, [listener, creature], Notes(ledger))?.Result switch
        {
            0 => false,
            1 => true,
            _ => null,
        };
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
        Creature actor,
        Func<MoveAttack, IEnumerable<ForecastEffect>> attack,
        Ledger ledger
    )
    {
        GameCardStages modifiers = new(actor, null, combat, map, listeners);
        return [.. trace.Steps.SelectMany(ToEffects), .. NewNotes(trace, ledger)];

        IEnumerable<ForecastEffect> ToEffects(object step)
        {
            return step switch
            {
                MoveAttack hits => attack(hits),
                CardStep
                    {
                        Target: CardTarget.One
                        {
                            Id: var target,
                        },
                    } given =>
                    [
                        new Deferred(l => l[target].IsAlive && stages.FightContinues(l) ? Give(given, target, l) : []),
                    ],
                // The game passes over the dead.
                Hit hit => [new Deferred(l => [new Hit(hit.Requests.Where(r => l[r.Target].IsAlive).ToList())])],
                // One that dies partway through has left, but one that starts out dead comes back.
                Heal heal => [heal with { Revives = !ledger[heal.Target].IsAlive }],
                _ => [(ForecastEffect)step],
            };
        }

        IReadOnlyList<ForecastEffect> Give(CardStep step, CreatureId target, Ledger now)
        {
            return step switch
            {
                CardBlock block =>
                [
                    new GainBlock(
                        target,
                        modifiers.ModifyBlock(target, block.Amount, block.Flags, now),
                        Source: model.Id.ToString()
                    ),
                ],
                CardPower power => modifiers.ModifyPower(
                    new ChangePower(target, power.PowerId, power.Amount),
                    false,
                    now
                ),
                _ => throw new InvalidOperationException($"There is no rule for {step}."),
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

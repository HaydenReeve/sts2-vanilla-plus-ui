using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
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

    /// <summary>
    ///     What the game runs for every attack and move, and for every hit and gain of block in them.
    /// </summary>
    private static readonly IReadOnlyList<MethodBase> steps =
    [
        AccessTools.Method(typeof(Creature), nameof(Creature.TakeTurn)),
        AccessTools.Method(typeof(MonsterModel), nameof(MonsterModel.PerformMove)),
        AccessTools.Method(typeof(MoveState), nameof(MoveState.PerformMove)),
        AccessTools.Method(typeof(AttackCommand), nameof(AttackCommand.Execute)),
        .. AccessTools.GetDeclaredMethods(typeof(CreatureCmd)).Where(m => m.Name == nameof(CreatureCmd.GainBlock)),
    ];

    private readonly ICombatState combat;
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    /// <summary>
    ///     The moves that do the same whatever state the round is in.
    /// </summary>
    private readonly Dictionary<Lambda, Trace?> moves = new();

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

        if (notes.Count > 0 || !moves.TryGetValue(move, out Trace? trace))
        {
            object?[] targets = combat.PlayerCreatures.ToArray<object?>();
            object?[] values = move.Method.IsStatic ? [targets] : [move.Target, targets];
            trace = Follow(move.Method, values, monster.Monster!, CombatSide.Enemy, ledger, notes, out bool asked);
            if (!asked && notes.Count == 0)
                moves[move] = trace;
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
        MethodInfo method = listener.GetType().GetMethod(hook)!;
        IEnumerable<object?> values = method
            .GetParameters()
            .Select(p => arguments.GetValueOrDefault(p.Name!, CodeTracer.Unknown));
        return Follow(method, [listener, .. values], listener, side, ledger, Notes(ledger), out _) is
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
        MethodInfo method = listener.GetType().GetMethod(hook)!;
        return Follow(method, [listener, creature], listener, side, ledger, Notes(ledger), out _)?.Result switch
        {
            0 => false,
            1 => true,
            _ => null,
        };
    }

    /// <summary>
    ///     Returns the names of the game's own steps through a hit, a gain of block, or a move that
    ///     another mod's patch may change in this fight. No reader sees those steps, so every number is in
    ///     doubt.
    /// </summary>
    public IReadOnlyList<string> ChangedSteps(Ledger ledger)
    {
        return steps.Where(s => OtherMods.MayChange(s) && IsChanged(s)).Select(s => s.Name).Distinct().ToList();

        bool IsChanged(MethodBase step)
        {
            FightVocabulary vocabulary = new(combat, ledger, listeners, CombatSide.Enemy, step.Name);
            // An attack starts with its command, and everything else is unknown.
            IEnumerable<object?> values = step.GetParameters().Select(_ => CodeTracer.Unknown);
            if (!step.IsStatic)
                values = values.Prepend(new Stub(step.DeclaringType));

            return new CodeTracer(vocabulary).IsChanged(step, values.ToList());
        }
    }

    private Trace? Follow(
        MethodBase method,
        IReadOnlyList<object?> values,
        AbstractModel model,
        CombatSide side,
        Ledger ledger,
        ImmutableDictionary<(object, object), object?> notes,
        out bool asked
    )
    {
        FightVocabulary vocabulary = new(combat, ledger, listeners, side, model.Id.ToString());
        Trace? trace = ModelCode.Follow(
            new CodeTracer(vocabulary),
            method,
            values,
            Trace.Empty with { Memory = notes }
        );
        asked = vocabulary.Asked;
        return trace;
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

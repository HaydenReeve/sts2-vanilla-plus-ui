using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows the fight as the forecast has it, for the code of a monster's move and for what a model
///     does when a creature is hit or dies. A step is a <see cref="ForecastEffect"/>, a
///     <see cref="MoveAttack"/>, or a <see cref="CardBlock"/> or <see cref="CardPower"/> that the
///     game's modifiers have yet to change.
/// </summary>
/// <param name="combat">The live combat.</param>
/// <param name="ledger">
///     The state to answer from, in place of the live creatures' own.
/// </param>
/// <param name="listeners">
///     Makes the powers a creature has gained in the round.
/// </param>
/// <param name="side">Whose turn it is.</param>
/// <param name="model">
///     The model whose code it is, which the display shows as the cause. See
///     <see cref="HpLoss.Source"/>.
/// </param>
internal sealed class FightVocabulary
    (ICombatState combat, Ledger ledger, LedgerListeners listeners, CombatSide side, AbstractModel model) : ICallReader
{
    /// <summary>
    ///     A note on a creature that has gained block nobody can put a number to, which only matters once
    ///     something hits it.
    /// </summary>
    public const string UNKNOWN_BLOCK = "unknown block";

    private readonly Dictionary<CreatureId, List<PowerModel>> gained = new();
    private readonly string source = model.Id.ToString();

    /// <summary>
    ///     Whether the code asked for something a round can change, so its steps hold for this ledger
    ///     only.
    /// </summary>
    public bool Asked { get; private set; }

    public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Type type = method.DeclaringType!;

        // The run's ascension stays the same, and decides the numbers of most moves.
        if (type == typeof(AscensionHelper))
        {
            return method.Name == nameof(AscensionHelper.HasAscension)
                ? new Call(AscensionHelper.HasAscension((AscensionLevel)arguments[0]!) ? 1 : 0)
                : null;
        }

        if (CardVocabulary.ReadAnywhere(method, arguments) is
            { } shared)
            return shared;

        // What the code makes takes no part in the round, and only its type matters.
        if (type == typeof(ModelDb) && method.IsGenericMethod)
            return new Call(new Stub(method.GetGenericArguments()[0]));

        if (method.Name == nameof(MonsterModel.ToMutable))
            return new Call(arguments[0] is AbstractModel made ? new Stub(made.GetType()) : arguments[0]);

        if (method.Name == nameof(ICombatState.CreateCreature))
            return new Call(new Stub(typeof(Creature)));

        // How the bar shows a creature's HP doesn't change it.
        if (type == typeof(Creature) && method.Name == "set_HpDisplay")
            return new Call(null);

        // The compiler makes this list for a lone item.
        if (method.IsConstructor && type.Name.StartsWith("<>z__ReadOnlySingleElementList", StringComparison.Ordinal))
            return new Call(new[] { arguments[^1] });

        if (type == typeof(DamageCmd))
            return new Call(new MoveAttack(Command.Whole(arguments[0]), 1));

        if (type == typeof(AttackCommand))
            return ReadAttack(method, arguments);

        // Only the code of a move the monster changes to matters, so that stands for the whole move.
        if (type == typeof(MoveState) && method.IsConstructor)
            return new Call(arguments.OfType<Lambda>().FirstOrDefault() ?? CodeTracer.Unknown) { KeepsMethods = true };

        if (type == typeof(MoveState) && arguments[0] is Lambda)
            return new Call(CodeTracer.Unknown) { KeepsMethods = true };

        // Around a potion's own code, the game only takes the potion away and tells the listeners. The dead
        // hold no notes, so this one comes after a potion that brings its owner back.
        if (method.Name == nameof(PotionModel.OnUseWrapper) && arguments[0] is PotionModel potion)
        {
            MethodInfo use = AccessTools.Method(potion.GetType(), "OnUse");
            return at.Follow(use, [potion, .. arguments.Skip(1)]) is
                { } used
                ? new Call(null, [.. used.Steps.Skip(at.Steps.Count), Used(potion)])
                : Call.Unreadable;
        }

        if (method.Name == nameof(ImpaledPower.DislodgeAllArrows) && arguments[0] is ImpaledPower impaled)
            return Dislodge(impaled, at);

        if (type == typeof(MonsterModel) && method.Name == nameof(MonsterModel.SetMoveImmediate))
        {
            return ReplaceMoveOf(
                (arguments[0] as MonsterModel)?.Creature,
                arguments[1] is MoveState state ? FightCode.Of(state) : arguments[1] as Lambda,
                arguments[2] is 1
            );
        }

        if (method.Name == "get_Amount" && arguments[0] is PowerModel power)
            return new Call(AmountOf(power, at));

        if (type == typeof(Creature)
            && arguments.Count > 0
            && arguments[0] is Creature creature
            && StateOf(creature) is
                { } found)
        {
            // The rest, such as whose pet it is, no round changes.
            Call? answer = ReadCreature(method, creature, found, at);
            Asked |= answer is not null;
            return answer;
        }

        if (type.IsAssignableTo(typeof(ICombatState)) && method.Name == "get_CurrentSide")
            return new Call((int)side);

        if (type.IsAssignableTo(typeof(ICombatState))
            && method is MethodInfo
            {
                ReturnType: var returned,
            }
            && returned.IsAssignableTo(typeof(IEnumerable<Creature>))
            && arguments.All(a => a is ICombatState or Creature))
        {
            Asked = true;
            IEnumerable<Creature> creatures = (IEnumerable<Creature>)method.Invoke(
                arguments[0],
                arguments.Skip(1).ToArray()
            )!;
            // A dead player stays in the combat, as does an enemy that was dead already.
            return new Call(
                creatures.Where(c => c.IsPlayer || c.IsDead || StateOf(c)?.IsAlive != false).ToArray<object?>()
            );
        }

        // The types inside a command's hold what the compiler makes of its lambdas.
        return type.Namespace == typeof(CreatureCmd).Namespace && !type.IsNested
            ? ReadCommand(method, arguments, at)
            : null;
    }

    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return CardVocabulary.IsChanged(method, arguments, null, at, FightCode.HolderOf(model));
    }

    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        return AnyMoment.IsFixed(field, holder);
    }

    public bool CanWrite(FieldInfo field)
    {
        return CardVocabulary.CanKeep(field);
    }

    public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
    {
        return OtherMods.NotesOf(method);
    }

    /// <summary>
    ///     Returns the note that <paramref name="potion"/> has been used up, on the player who had it.
    /// </summary>
    public static ChangePower Used(PotionModel potion)
    {
        int slot = potion.Owner.GetPotionSlotIndex(potion);
        return new ChangePower(
            CreatureMap.IdOf(potion.Owner.Creature),
            PowerKeys.Note(potion, $"used from slot {slot}"),
            1
        );
    }

    /// <summary>
    ///     Reads an escape, before which each arrow in the creature comes loose.
    /// </summary>
    private Call Leave(Command escape, ITracePoint at)
    {
        List<object> steps = [];

        foreach (ImpaledPower impaled in (escape["creature"] as Creature)?.GetPowerInstances<ImpaledPower>() ?? [])
        {
            if (Dislodge(impaled, at) is not
                {
                    Steps:
                    { } loose,
                })
                return Call.Unreadable;

            steps.AddRange(loose);
        }

        return escape.Targets.Count == 0
            ? Call.Unreadable
            : new Call(
                CodeTracer.Unknown,
                [.. steps, .. escape.Targets.Select(t => new Leave(((CardTarget.One)t).Id))]
            );
    }

    /// <summary>
    ///     Reads what the listeners do as each arrow in a creature comes loose, which changes nothing by
    ///     itself.
    /// </summary>
    private Call Dislodge(ImpaledPower impaled, ITracePoint at)
    {
        List<object> steps = [];

        foreach (AbstractModel listener in combat
                     .IterateHookListeners()
                     .Where(l => ModelCode.Answers(l.GetType(), nameof(AbstractModel.AfterArrowDislodged))))
        {
            MethodInfo hook = ModelCode.HookOf(listener.GetType(), nameof(AbstractModel.AfterArrowDislodged));

            foreach (ArrowSlot arrow in impaled.Arrows)
            {
                if (at.Follow(hook, [listener, impaled, arrow, CodeTracer.Unknown, CodeTracer.Unknown]) is not
                    { } trace)
                    return Call.Unreadable;

                steps.AddRange(trace.Steps.Skip(at.Steps.Count));
            }
        }

        return new Call(null, steps);
    }

    private Call ReadAttack(MethodBase method, IReadOnlyList<object?> arguments)
    {
        // Every attack here is a monster's.
        if (method.Name == "get_ModelSource")
            return new Call(new Stub(typeof(MonsterModel)));

        if (method.Name == "get_Attacker")
            return new Call(FightCode.HolderOf(model));

        if (arguments[0] is not MoveAttack attack)
            return method.IsSpecialName ? new Call(CodeTracer.Unknown) : Call.Unreadable;

        return method.Name switch
        {
            nameof(AttackCommand.Execute) => new Call(CodeTracer.Unknown, [attack]),
            nameof(AttackCommand.WithHitCount) => new Call(attack with { Hits = arguments[1] as int? }, null, true),
            _ when method.IsSpecialName => new Call(CodeTracer.Unknown),
            // A monster's attack reaches every player, and the rest says how it looks.
            _ => new Call(attack),
        };
    }

    /// <summary>
    ///     Gives <paramref name="creature"/> another move, unless its own won't let go or it is dead.
    /// </summary>
    private Call ReplaceMoveOf(Creature? creature, Lambda? move, bool force)
    {
        if (creature is not
            {
                Monster:
                { } monster,
            }
            || StateOf(creature) is not
                { } state
            || move is null)
            return Call.Unreadable;

        return force || (state.NewMove is null && monster.NextMove.CanTransitionAway)
            ? new Call(null, [new ReplaceMove(state.Id, move)]) { KeepsMethods = true }
            : new Call(null) { KeepsMethods = true };
    }

    private CreatureState? StateOf(Creature? creature)
    {
        return CreatureMap.TryIdOf(creature) is
                { } id
            && ledger.Contains(id)
                ? ledger[id]
                : null;
    }

    private Call? ReadCreature(MethodBase method, Creature creature, CreatureState state, ITracePoint at)
    {
        bool isHurt = at.Steps.Any(s => s is MoveAttack or Hit or Kill or Heal or LeaveOut);
        bool isBlocked = isHurt || at.Steps.Any(s => s is CardBlock or ClearBlock);

        switch (method.Name)
        {
            case "get_CurrentHp" or "get_IsAlive" or "get_IsDead" when isHurt:
            case "get_Block" when isBlocked:
            case nameof(Creature.GetHpPercentRemaining):
                return new Call(CodeTracer.Unknown);

            case "get_CurrentHp":
                return new Call(state.Hp);

            case "get_IsAlive":
                return new Call(state.IsAlive ? 1 : 0);

            case "get_IsDead":
                return new Call(state.IsAlive ? 0 : 1);

            case "get_MaxHp":
                return new Call(state.MaxHp);

            case "get_Block":
                return new Call(state.Block);

            case "get_CanReceivePowers":
                return new Call(
                    (state.IsAlive && creature.IsDead) || Hook.ShouldAllowHitting(combat, creature) ? 1 : 0
                );

            case "get_Powers":
                return new Call(Held(creature, state, at).ToArray<object?>());

            case nameof(Creature.HasPower) or nameof(Creature.GetPower) or nameof(Creature.GetPowerInstances)
                or nameof(Creature.GetPowerAmount) when method.IsGenericMethod:
                PowerModel[] held = Held(creature, state, at)
                    .Where(method.GetGenericArguments()[0].IsInstanceOfType)
                    .ToArray();
                return new Call(
                    method.Name switch
                    {
                        nameof(Creature.HasPower) => held.Length > 0 ? 1 : 0,
                        nameof(Creature.GetPower) => held.FirstOrDefault(),
                        nameof(Creature.GetPowerInstances) => held.ToArray<object?>(),
                        _ => held is [var first, ..] ? AmountOf(first, at) : 0,
                    }
                );

            default:
                return null;
        }
    }

    /// <summary>
    ///     Returns the powers <paramref name="creature"/> has by now.
    /// </summary>
    private IEnumerable<PowerModel> Held(Creature creature, CreatureState state, ITracePoint at)
    {
        if (!gained.TryGetValue(state.Id, out List<PowerModel>? added))
            gained[state.Id] = added = listeners.Gained(state).ToList();

        return creature.Powers.Concat(added).Where(p => AmountOf(p, at) is not 0);
    }

    /// <summary>
    ///     Returns how much of <paramref name="power"/> its owner has after the steps so far.
    /// </summary>
    private object AmountOf(PowerModel power, ITracePoint at)
    {
        if (LedgerListeners.OwnerOf(power) is not
                { } owner
            || StateOf(owner) is not
                { } state)
            return CodeTracer.Unknown;

        // The ledger holds only the sum of several separate copies.
        if (owner.Powers.Count(p => p.Id == power.Id) > 1)
            return power.Amount;

        Asked = true;
        string key = PowerKeys.Of(power);
        return at.Steps.Any(s => s is CardPower given && given.PowerId == key)
            ? CodeTracer.Unknown
            : state.PowerAmount(key)
            + at.Steps.OfType<ChangePower>().Where(c => c.Target == state.Id && c.PowerId == key).Sum(c => c.Delta);
    }

    private Call? ReadCommand(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Command command = new(method, arguments, at);

        switch (method.DeclaringType!.Name, method.Name)
        {
            case (nameof(CreatureCmd), nameof(CreatureCmd.Add)):
                return new Call(new Stub(typeof(Creature)), [new Join(source)]);

            case (nameof(CreatureCmd), nameof(CreatureCmd.TriggerAnim)):
                return new Call(CodeTracer.Unknown);

            case (nameof(CreatureCmd), nameof(CreatureCmd.Escape)):
                return Leave(command, at);

            case (nameof(CreatureCmd), nameof(CreatureCmd.SetMaxHp)) when command.Amount is
                { } maxHp:
                return Each(t => new SetMaxHp(t, (int)maxHp));

            // A creature with more HP than its new maximum takes the difference as damage first.
            case (nameof(CreatureCmd), nameof(CreatureCmd.LoseMaxHp)) when command.Amount is
                    { } less
                && command.Targets is [CardTarget.One loser]:
                CreatureState shrunk = ledger[loser.Id];
                int most = shrunk.MaxHp - (int)less;
                return new Call(
                    CodeTracer.Unknown,
                    most < shrunk.Hp
                        ?
                        [
                            new Hit(
                                new DamageRequest(
                                    shrunk.Id,
                                    shrunk.Hp - most,
                                    null,
                                    DamageFlags.Unblockable | DamageFlags.Unpowered,
                                    source
                                )
                            ),
                            new SetMaxHp(shrunk.Id, Math.Max(1, most)),
                        ]
                        : [new SetMaxHp(shrunk.Id, Math.Max(1, most))]
                );

            case (nameof(CreatureCmd), nameof(CreatureCmd.Stun)):
                // Without a move of its own, a stun is followed to the one it gives.
                return !command.Has("stunMove")
                    ? null
                    :
                    StateOf(command["creature"] as Creature)?.IsAlive == false
                        ?
                        new Call(null) { KeepsMethods = true }
                        : ReplaceMoveOf(command["creature"] as Creature, command["stunMove"] as Lambda, false);

            case (nameof(CreatureCmd), nameof(CreatureCmd.GainBlock)) when command is
            {
                Amount:
                { } block,
                Flags:
                { } flags,
            }:
                return Each(t => new CardBlock(t, block, flags) { FromCard = false });

            case (nameof(CreatureCmd), nameof(CreatureCmd.GainBlock)):
                return Each(t => new ChangePower(t, UNKNOWN_BLOCK, 1));

            case (nameof(CreatureCmd), nameof(CreatureCmd.LoseBlock)) when command.Amount is
                    { } lost
                && !at.Steps.Any(s => s is CardBlock or MoveAttack or Hit):
                return Each(t => new ClearBlock(t, Math.Max(0, ledger[t].Block - (int)lost)));

            case (nameof(CreatureCmd), nameof(CreatureCmd.Damage)) when command is
                {
                    Amount:
                    { } damage,
                    Flags:
                    { } props,
                }
                && command["dealer"] is null or Creature:
                CreatureId? dealer = CreatureMap.TryIdOf(command["dealer"] as Creature);
                return Together(all =>
                    [
                        new Hit(all.Select(t => new DamageRequest(t, damage, dealer, props, source)).ToList()),
                    ]
                );

            // The game cuts a fraction once, as the HP goes up.
            case (nameof(CreatureCmd), nameof(CreatureCmd.Heal)) when (command["amount"] as decimal?
                    ?? command["amount"] as int?) is
                { } healed:
                return Each(t => new Heal(t, (int)healed, source));

            case (nameof(CreatureCmd), nameof(CreatureCmd.Kill)):
                return Each(t => new Kill(t, source));

            // The rest changes the HP or the block of the creatures it names, in ways nobody reads here.
            case (nameof(CreatureCmd), _):
                return Each(t => new LeaveOut(t, source));

            case (nameof(PowerCmd), nameof(PowerCmd.Apply)) when command.Amount is
                    { } given
                && (method.IsGenericMethod ? method.GetGenericArguments()[0] : (command["power"] as Stub)?.Type) is
                { } kind:
                return Each(t =>
                    new CardPower(t, PowerKeys.Of(PowerKeys.ModelOf(kind)), (int)given) { FromCard = false }
                );

            case (nameof(PowerCmd), nameof(PowerCmd.Remove)) when method.IsGenericMethod:
                return arguments[0] is Creature holder
                    && StateOf(holder) is
                        { } state
                        ? Change(
                            Held(holder, state, at).FirstOrDefault(method.GetGenericArguments()[0].IsInstanceOfType),
                            null,
                            at
                        )
                        : Call.Unreadable;

            case (nameof(PowerCmd), nameof(PowerCmd.Remove)):
                return Change(command["power"], null, at);

            case (nameof(PowerCmd), nameof(PowerCmd.Decrement)):
                return Change(command["power"], -1, at);

            case (nameof(PowerCmd), nameof(PowerCmd.ModifyAmount)) when command.Amount is
                { } offset:
                return Change(command["power"], (int)offset, at);

            // None of these changes HP, block, or a power by itself.
            case (nameof(CardPileCmd) or nameof(CardCmd) or nameof(PlayerCmd) or nameof(RewardsCmd) or nameof(PotionCmd)
                or nameof(RelicCmd) or nameof(ForgeCmd), _):
                return new Call(CodeTracer.Unknown);

            default:
                return Call.Unreadable;
        }

        Call Each(Func<CreatureId, object> step)
        {
            return Together(t => t.Select(step).ToArray());
        }

        Call Together(Func<IReadOnlyList<CreatureId>, IReadOnlyList<object>> steps)
        {
            bool isNobody
                = (command["target"] ?? command["targets"] ?? command["creature"] ?? command["creatures"]) is Stub
                or object?[]
                {
                    Length: 0,
                };
            return isNobody ? new Call(CodeTracer.Unknown) :
                command.Targets.Count == 0 ? Call.Unreadable : new Call(
                    CodeTracer.Unknown,
                    steps(command.Targets.Cast<CardTarget.One>().Select(t => t.Id).ToList())
                );
        }
    }

    /// <summary>
    ///     Changes the amount of <paramref name="target"/> by <paramref name="delta"/>, or takes all of it
    ///     away. A power that goes may do something as it does.
    /// </summary>
    private Call Change(object? target, int? delta, ITracePoint at)
    {
        if (target is null)
            return new Call(CodeTracer.Unknown);

        if (target is not PowerModel power
            || LedgerListeners.OwnerOf(power) is not
                { } owner
            || AmountOf(power, at) is not int amount)
            return Call.Unreadable;

        List<object> steps = [new ChangePower(CreatureMap.IdOf(owner), PowerKeys.Of(power), delta ?? -amount)];

        if (delta is null || amount + delta == 0)
        {
            if (at.Follow(((Delegate)power.AfterRemoved).Method, [power, owner]) is not
                { } gone)
                return Call.Unreadable;

            steps.AddRange(gone.Steps.Skip(at.Steps.Count));
        }

        return new Call(CodeTracer.Unknown, steps);
    }
}

/// <summary>
///     An attack in the code of a move, before any modifier. A number the code doesn't give is
///     <see langword="null"/>.
/// </summary>
internal sealed record MoveAttack(decimal? Damage, int? Hits);

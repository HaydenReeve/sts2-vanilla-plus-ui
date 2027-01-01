using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows the fight as the forecast has it, for the code of a monster's move and for what a model
///     does when a creature is hit or dies. A step is a <see cref="ForecastEffect"/>, a
///     <see cref="MoveAttack"/>, an <see cref="OrbCommand"/>, a <see cref="CardAgain"/>, or a
///     <see cref="CardBlock"/> or <see cref="CardPower"/> that the game's modifiers have yet to
///     change.
/// </summary>
/// <param name="combat">The live combat.</param>
/// <param name="ledger">
///     The state to answer from, in place of the live creatures' own.
/// </param>
/// <param name="listeners">
///     Makes the powers a creature has gained in the round.
/// </param>
/// <param name="turns">
///     Says which round and turn <paramref name="step"/> comes in.
/// </param>
/// <param name="step">Where in the round the code runs.</param>
/// <param name="model">
///     The model whose code it is, which the display shows as the cause. See
///     <see cref="HpLoss.Source"/>.
/// </param>
internal sealed class FightVocabulary
(
    ICombatState combat,
    Ledger ledger,
    LedgerListeners listeners,
    PlayerTurns turns,
    RoundStep step,
    AbstractModel model
)
    : ICallReader
{
    /// <summary>
    ///     A note on a creature that has gained block nobody can put a number to, which only matters once
    ///     something hits it.
    /// </summary>
    public const string UNKNOWN_BLOCK = "unknown block";

    /// <summary>
    ///     A note on a creature that something has hit in the round, before the players' next turn, and
    ///     that block didn't save. Only a model that looks back at such hits needs it.
    /// </summary>
    public const string HIT = "hit this turn";

    private static readonly AccessTools.FieldRef<CombatHistoryEntry, Dictionary<ulong, int>> turnNumbers
        = AccessTools.FieldRefAccess<CombatHistoryEntry, Dictionary<ulong, int>>("_playerTurnNumbers");

    /// <summary>
    ///     Each question the code asked of the ledger, as whether another ledger answers it the same.
    /// </summary>
    private readonly List<Func<Ledger, bool>> answers = [];

    private readonly Dictionary<CreatureId, List<PowerModel>> gained = new();
    private readonly string source = model.Id.ToString();
    private int picks;

    /// <summary>
    ///     How many of <see cref="answers"/> came before the code heard <see cref="Lives"/>.
    /// </summary>
    private int? told;

    /// <summary>
    ///     Whether the code may run inside one of the game's commands, to answer it. A hook for the start
    ///     or the end of a turn never does. Nor does the move of an enemy, and the patches around the move
    ///     are a matter for <see cref="IntentReader"/>.
    /// </summary>
    public bool IsAnswer { get; init; }

    /// <summary>
    ///     The creatures the code lets chance pick from, or none when it doesn't or picks more than once.
    /// </summary>
    public IReadOnlyList<CreatureId> Choices { get; private set; } = [];

    /// <summary>
    ///     The one of <see cref="Choices"/> that chance picks, or <see langword="null"/> while nobody has
    ///     said.
    /// </summary>
    public Creature? Picked { get; init; }

    /// <summary>
    ///     The first creature that the code asks about after it has hit someone, as whether that lives, or
    ///     <see langword="null"/> when it never asks. Only the ledger can say, once the hits have landed.
    /// </summary>
    public Survival? Asked { get; private set; }

    /// <summary>
    ///     The answer to <see cref="Asked"/>, or <see langword="null"/> while nobody has said.
    /// </summary>
    public bool? Lives { get; init; }

    /// <summary>
    ///     Whether the code is what a power does as it goes. The game has taken a dead enemy out of the
    ///     fight by then.
    /// </summary>
    public bool IsGone { get; init; }

    /// <inheritdoc/>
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

        if (type == typeof(Rng) && method.Name == nameof(Rng.NextItem) && arguments[^1] is object?[] items)
            return Pick(items);

        if (CardAgain.Read(method, arguments, at, step) is
            { } played)
            return played;

        if (CardVocabulary.ReadAnywhere(method, arguments, at) is
            { } shared)
            return shared;

        // The fight is still in the turn that the forecast starts from.
        if (method.Name == "get_RoundNumber" && arguments is [ICombatState])
            return new Call(turns.RoundAt(step, combat));

        if (method.Name == "get_TurnNumber" && arguments is [PlayerCombatState own])
            return new Call(turns.TurnAt(step, own));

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

        if (type == typeof(DamageCmd) || (type == typeof(AttackCommand) && method.IsConstructor))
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

        // The round adds to the history, so the code has to say which part of it to look at.
        if (type == typeof(CombatHistory) && method.Name == "get_Entries")
            return new Call(arguments[0]);

        if (method is
            {
                Name: nameof(Enumerable.OfType), IsGenericMethod: true,
            }
            && arguments[0] is CombatHistory history)
            return new Call(ReadHistory(history, method.GetGenericArguments()[0], at));

        if (method.Name == nameof(CombatHistoryEntry.HappenedLastPlayerTurn)
            && arguments is [CombatHistoryEntry entry, Player asking])
        {
            return new Call(
                turnNumbers(entry).TryGetValue(asking.NetId, out int number)
                && number == turns.TurnAt(step, asking.PlayerCombatState!) - 1
                    ? 1
                    : 0
            );
        }

        if (type == typeof(OrbQueue)
            && method.IsSpecialName
            && combat.Players.FirstOrDefault(p => p.PlayerCombatState?.OrbQueue == arguments[0]) is
                { } player)
            return new Call(ReadRow(method, CreatureMap.IdOf(player.Creature), at));

        if (type == typeof(Creature)
            && arguments.Count > 0
            && arguments[0] is Creature creature
            && IdOf(creature) is
                { } found)
            return ReadCreature(method, creature, found, at);

        if (type.IsAssignableTo(typeof(ICombatState)) && method.Name == "get_CurrentSide")
            return new Call((int)ReactionReader.SideAt(step));

        if (type.IsAssignableTo(typeof(ICombatState))
            && method is MethodInfo
            {
                ReturnType: var returned,
            }
            && returned.IsAssignableTo(typeof(IEnumerable<Creature>))
            && arguments.All(a => a is ICombatState or Creature))
        {
            IEnumerable<Creature> creatures = (IEnumerable<Creature>)method.Invoke(
                arguments[0],
                arguments.Skip(1).ToArray()
            )!;
            // A dead player stays in the combat, as does an enemy that was dead already.
            return new Call(creatures.Where(c => c.IsPlayer || c.IsDead || IsAlive(c) != false).ToArray<object?>());
        }

        // The types inside a command's hold what the compiler makes of its lambdas.
        return type.Namespace == typeof(CreatureCmd).Namespace && !type.IsNested
            ? ReadCommand(method, arguments, at)
            : null;
    }

    /// <inheritdoc/>
    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return CardVocabulary.IsChanged(method, arguments, null, at, FightCode.HolderOf(model));
    }

    /// <inheritdoc/>
    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        // What an orb has charged or spent by now is in the ledger alone.
        return holder switch
        {
            OrbQueue => field.Name == "_owner",
            OrbModel => field.DeclaringType!.IsAssignableFrom(typeof(OrbModel)),
            // The note doesn't say whose hit it was, or how hard.
            DamageReceivedEntry
            {
                Result: NotedHit,
            } => field.Name is not ("<Dealer>k__BackingField" or "<CardSource>k__BackingField"
                or "<CurrentSide>k__BackingField"),
            NotedHit => field.Name is "<Receiver>k__BackingField" or "<WasFullyBlocked>k__BackingField",
            // The game's own models only look at these where they are still the same.
            _ => UnreadEffects.MayFollow(model.GetType())
                ? AnyMoment.IsLasting(field, holder)
                : AnyMoment.IsFixed(field, holder),
        };
    }

    /// <inheritdoc/>
    public bool CanWrite(FieldInfo field)
    {
        return CardVocabulary.CanKeep(field);
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
    {
        return OtherMods.NotesOf(method);
    }

    /// <inheritdoc/>
    public bool IsUnset(FieldInfo scope, ITracePoint at)
    {
        return OtherMods.IsUnset(scope, combat, IsAnswer, at);
    }

    /// <summary>
    ///     Whether the code that was read takes the same steps in <paramref name="other"/>, because
    ///     everything it asked has the same answer there.
    /// </summary>
    public bool Holds(Ledger other)
    {
        return answers.TrueForAll(a => a(other));
    }

    /// <summary>
    ///     Whether what the code asked after it heard <see cref="Lives"/> has the same answers in
    ///     <paramref name="other"/>, where its hits have landed.
    /// </summary>
    public bool StillHolds(Ledger other)
    {
        return answers.Skip(told ?? 0).All(a => a(other));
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
    ///     Lets chance pick one of <paramref name="items"/>. An enemy that has joined in the round can be
    ///     picked too, and only <see cref="RandomChoice"/> knows of it.
    /// </summary>
    private Call Pick(object?[] items)
    {
        if (items.Length == 0)
            return new Call(null);

        if (items.Length == 1 && Ask(l => l.JoinedBy is null))
            return new Call(items[0]);

        List<CreatureId> choices = items.OfType<Creature>().Select(CreatureMap.IdOf).ToList();
        picks++;
        Choices = picks == 1 && choices.Count == items.Length ? choices : [];
        return new Call(picks == 1 && Picked is not null ? Picked : CodeTracer.Unknown);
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
            || IdOf(creature) is not
                { } id
            || move is null)
            return Call.Unreadable;

        return force || (monster.NextMove.CanTransitionAway && Ask(l => l[id].NewMove is null))
            ? new Call(null, [new ReplaceMove(id, move)]) { KeepsMethods = true }
            : new Call(null) { KeepsMethods = true };
    }

    /// <summary>
    ///     Answers <paramref name="question"/> from the ledger, and remembers it for <see cref="Holds"/>.
    ///     Everything the code learns about the round goes through here.
    /// </summary>
    private T Ask<T>(Func<Ledger, T> question)
    {
        T answer = question(ledger);
        answers.Add(other => EqualityComparer<T>.Default.Equals(question(other), answer));
        return answer;
    }

    /// <summary>
    ///     Returns the identifier of <paramref name="creature"/>, or <see langword="null"/> when the
    ///     ledger doesn't have it.
    /// </summary>
    private CreatureId? IdOf(Creature? creature)
    {
        return CreatureMap.TryIdOf(creature) is
                { } id
            && Ask(l => l.Contains(id))
                ? id
                : null;
    }

    private bool? IsAlive(Creature? creature)
    {
        return IdOf(creature) is
            { } id
            ? Ask(l => l[id].IsAlive)
            : null;
    }

    /// <summary>
    ///     Returns the entries of <paramref name="kind"/> in the game's history, with the hits that the
    ///     round has added. The forecast plays no cards of its own, and nobody notes the rest.
    /// </summary>
    private object ReadHistory(CombatHistory history, Type kind, ITracePoint at)
    {
        if (kind == typeof(CardPlayStartedEntry) || kind == typeof(CardPlayFinishedEntry))
            return history.Entries.Where(kind.IsInstanceOfType).ToArray<object?>();

        if (kind != typeof(DamageReceivedEntry) || MayHurt(at))
            return CodeTracer.Unknown;

        IEnumerable<DamageReceivedEntry> noted = combat
            .Creatures.Where(c => IdOf(c) is
                    { } id
                && Ask(l => l[id].PowerAmount(HIT) > 0)
            )
            .Select(c => new DamageReceivedEntry(
                    new NotedHit(c),
                    c,
                    null,
                    null,
                    combat.RoundNumber,
                    combat.CurrentSide,
                    history,
                    combat.Players
                )
            );
        return history.Entries.OfType<DamageReceivedEntry>().Concat(noted).ToArray<object?>();
    }

    private static bool MayHurt(ITracePoint at)
    {
        return at.Steps.Any(s => s is MoveAttack or Hit or Kill or Heal or LeaveOut or OrbCommand);
    }

    /// <summary>
    ///     Returns the question whether <paramref name="creature"/> lives by now, or
    ///     <see langword="null"/> when the steps so far hurt someone in a way that the ledger alone
    ///     doesn't decide.
    /// </summary>
    private static Survival? SurvivalOf(CreatureId creature, ITracePoint at)
    {
        int last = at.Steps.FindLastIndex(s => s is Hit or Kill);
        return at.Steps.Any(s => s is MoveAttack or Heal or LeaveOut or OrbCommand)
            ? null
            : new Survival(creature, last + 1);
    }

    /// <summary>
    ///     Returns the orbs a player holds or how many slots they have, which is unknown once the code has
    ///     changed either. It never asks about a whole <see cref="OrbRow"/>, because that equals one with
    ///     other orbs of the same kind, and the code reads the orbs themselves.
    /// </summary>
    private object ReadRow(MethodBase method, CreatureId owner, ITracePoint at)
    {
        return at.Steps.Any(s => s is OrbCommand)
            ? CodeTracer.Unknown
            : method.Name switch
            {
                "get_Orbs" when Ask(l => l[owner].Orbs?.Orbs) is
                    { } orbs => orbs.Select(o => o.Model).ToArray<object?>(),
                "get_Capacity" when Ask(l => l[owner].Orbs?.Slots) is
                    { } slots => slots,
                _ => CodeTracer.Unknown,
            };
    }

    private Call? ReadCreature(MethodBase method, Creature creature, CreatureId id, ITracePoint at)
    {
        bool isHurt = MayHurt(at);
        bool isBlocked = isHurt || at.Steps.Any(s => s is CardBlock or ClearBlock);

        switch (method.Name)
        {
            case "get_IsAlive" or "get_IsDead" when isHurt
                && SurvivalOf(id, at) is
                    { } survival:
                Asked ??= survival;
                if (Lives is null || survival != Asked)
                    return new Call(CodeTracer.Unknown);

                // An answer to the hit can have given it a power.
                gained.Clear();
                told ??= answers.Count;
                return new Call(Lives == (method.Name == "get_IsAlive") ? 1 : 0);

            case "get_CurrentHp" or "get_IsAlive" or "get_IsDead" when isHurt:
            case "get_Block" when isBlocked:
            case nameof(Creature.GetHpPercentRemaining):
                return new Call(CodeTracer.Unknown);

            case "get_CurrentHp":
                return new Call(Ask(l => l[id].Hp));

            case "get_IsAlive":
                return new Call(Ask(l => l[id].IsAlive) ? 1 : 0);

            case "get_IsDead":
                return new Call(Ask(l => l[id].IsAlive) ? 0 : 1);

            case "get_CombatState" when IsGone && creature.IsEnemy && !Ask(l => l[id].IsAlive):
                return new Call(null);

            case "get_MaxHp":
                return new Call(Ask(l => l[id].MaxHp));

            case "get_Block":
                return new Call(Ask(l => l[id].Block));

            case "get_CanReceivePowers":
                return new Call(
                    (creature.IsDead && Ask(l => l[id].IsAlive)) || Hook.ShouldAllowHitting(combat, creature) ? 1 : 0
                );

            case "get_Powers":
                return new Call(Held(creature, id, at).ToArray<object?>());

            case nameof(Creature.HasPower) or nameof(Creature.GetPower) or nameof(Creature.GetPowerInstances)
                or nameof(Creature.GetPowerAmount) when method.IsGenericMethod:
                PowerModel[] held = Held(creature, id, at)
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
    private IEnumerable<PowerModel> Held(Creature creature, CreatureId id, ITracePoint at)
    {
        if (!gained.TryGetValue(id, out List<PowerModel>? added))
        {
            Ask(l => l[id].Powers);
            gained[id] = added = listeners.Gained(ledger[id]).ToList();
        }

        return creature
            .Powers.Concat(added)
            .Where(p => AmountOf(p, at) is not 0
                && !at.Steps.Any(s => s is ChangePower
                    {
                        Removes: true,
                    } gone
                    && gone.Target == id
                    && gone.PowerId == PowerKeys.Of(p)
                )
            );
    }

    /// <summary>
    ///     Returns how much of <paramref name="power"/> its owner has after the steps so far. One that the
    ///     game has taken away still says how much there was.
    /// </summary>
    private object AmountOf(PowerModel power, ITracePoint at)
    {
        if (LedgerListeners.OwnerOf(power) is not
                { } owner
            || IdOf(owner) is not
                { } id)
            return CodeTracer.Unknown;

        // The ledger holds only the sum of several separate copies.
        if (owner.Powers.Count(p => p.Id == power.Id) > 1)
            return power.Amount;

        string key = PowerKeys.Of(power);
        return at.Steps.Any(s => s is CardPower given && given.PowerId == key)
            ? CodeTracer.Unknown
            : Ask(l => l[id].PowerAmount(key))
            + at
                .Steps.OfType<ChangePower>()
                .Where(c => c.Target == id && c.PowerId == key && !c.Removes)
                .Sum(c => c.Delta);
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
                (CreatureId shrunk, int hp) = (loser.Id, Ask(l => l[loser.Id].Hp));
                int most = Ask(l => l[shrunk].MaxHp) - (int)less;
                return new Call(
                    CodeTracer.Unknown,
                    most < hp
                        ?
                        [
                            new Hit(
                                new DamageRequest(
                                    shrunk,
                                    hp - most,
                                    null,
                                    DamageFlags.Unblockable | DamageFlags.Unpowered,
                                    source
                                )
                            ),
                            new SetMaxHp(shrunk, Math.Max(1, most)),
                        ]
                        : [new SetMaxHp(shrunk, Math.Max(1, most))]
                );

            case (nameof(CreatureCmd), nameof(CreatureCmd.Stun)):
                // Without a move of its own, a stun is followed to the one it gives.
                return !command.Has("stunMove") ? null :
                    IsAlive(command["creature"] as Creature) == false ? new Call(null) { KeepsMethods = true } :
                    ReplaceMoveOf(command["creature"] as Creature, command["stunMove"] as Lambda, false);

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
                return Each(t => new ClearBlock(t, Math.Max(0, Ask(l => l[t].Block) - (int)lost)));

            case (nameof(CreatureCmd), nameof(CreatureCmd.Damage)) when IsLongDead(command["dealer"])
                || (!MayHurt(at) && IsAlive(command["dealer"] as Creature) == false):
                return new Call(CodeTracer.Unknown);

            case (nameof(CreatureCmd), nameof(CreatureCmd.Damage)) when command is
                {
                    Amount:
                    { } damage,
                    Flags:
                    { } props,
                }
                && (command.Has("dealer") ? command["dealer"] is null or Creature : command["cardSource"] is null):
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
                { } kind
                && command["applier"] is null or Creature:
                return Each(t => new CardPower(t, PowerKeys.Of(PowerKeys.ModelOf(kind)), (int)given)
                    {
                        FromCard = false, Applier = CreatureMap.TryIdOf(command["applier"] as Creature),
                    }
                );

            case (nameof(PowerCmd), nameof(PowerCmd.Remove)) when method.IsGenericMethod:
                return arguments[0] is Creature holder
                    && IdOf(holder) is
                        { } id
                        ? Change(
                            Held(holder, id, at).FirstOrDefault(method.GetGenericArguments()[0].IsInstanceOfType),
                            null,
                            at
                        )
                        : Call.Unreadable;

            case (nameof(PowerCmd), nameof(PowerCmd.Remove)):
                return Change(command["power"], null, at);

            case (nameof(PowerCmd), nameof(PowerCmd.Decrement)):
                return Change(command["power"], -1, at);

            case (nameof(PowerCmd), nameof(PowerCmd.ModifyAmount)) when command.Amount is
                    { } offset
                && command["applier"] is null or Creature:
                return Change(command["power"], (int)offset, at, command["applier"] as Creature);

            case (nameof(OrbCmd), _) when OrbCalls.Read(method, command) is
                { } orbs:
                return new Call(CodeTracer.Unknown, [orbs]);

            // None of these changes HP, block, or a power by itself. While a card is played, something may answer
            // them, which nobody follows here.
            case (nameof(CardPileCmd) or nameof(CardCmd) or nameof(CardSelectCmd) or nameof(PlayerCmd)
                or nameof(RewardsCmd) or nameof(PotionCmd) or nameof(RelicCmd) or nameof(ForgeCmd), _)
                when step != RoundStep.CardPlay && !UnreadEffects.ChangesHpOrBlock(method):
                return new Call(CodeTracer.Unknown);

            default:
                return Call.Unreadable;
        }

        Call Each(Func<CreatureId, object> change)
        {
            return Together(t => t.Select(change).ToArray());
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
    ///     Whether <paramref name="dealer"/> is a creature that died before the round, which has left the
    ///     ledger. The game lets the dead deal no damage.
    /// </summary>
    private bool IsLongDead(object? dealer)
    {
        return dealer is Creature
            {
                IsDead: true,
            } gone
            && IdOf(gone) is null;
    }

    /// <summary>
    ///     Changes the amount of <paramref name="target"/> by <paramref name="delta"/> for
    ///     <paramref name="applier"/>, or takes all of it away. The game also takes away a power that
    ///     would have less than nothing left. A power that goes may do something as it does.
    /// </summary>
    private Call Change(object? target, int? delta, ITracePoint at, Creature? applier = null)
    {
        if (target is null)
            return new Call(CodeTracer.Unknown);

        if (target is not PowerModel power
            || LedgerListeners.OwnerOf(power) is not
                { } owner
            || AmountOf(power, at) is not int amount)
            return Call.Unreadable;

        if (amount + delta < 0 && !power.AllowNegative)
            delta = -amount;

        List<object> steps =
        [
            new ChangePower(CreatureMap.IdOf(owner), PowerKeys.Of(power), delta ?? -amount)
            {
                Applier = CreatureMap.TryIdOf(applier), Removes = delta is null,
            },
        ];

        if (delta is null || amount + delta == 0)
        {
            if (at.Follow(((Delegate)power.AfterRemoved).Method, [power, owner]) is not
                { } gone)
                return Call.Unreadable;

            steps.AddRange(gone.Steps.Skip(at.Steps.Count));
        }

        return new Call(CodeTracer.Unknown, steps);
    }

    /// <summary>
    ///     A hit in the round on a creature with the note <see cref="HIT"/>.
    /// </summary>
    private sealed class NotedHit(Creature receiver) : DamageResult(receiver, default(ValueProp));
}

/// <summary>
///     An attack in the code of a move, before any modifier. A number the code doesn't give is
///     <see langword="null"/>.
/// </summary>
internal sealed record MoveAttack(decimal? Damage, int? Hits);

/// <summary>
///     The question whether <paramref name="Creature"/> lives, after the first
///     <paramref name="Steps"/> steps of some code.
/// </summary>
internal readonly record struct Survival(CreatureId Creature, int Steps);

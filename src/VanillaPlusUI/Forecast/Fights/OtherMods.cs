using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

using CardPlay = MegaCrit.Sts2.Core.Entities.Cards.CardPlay;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows which of the game's methods a gameplay mod has changed with Harmony, so the forecast
///     doesn't take the game's own code for all that runs. A patch that only shows something, or keeps
///     notes for its own mod, changes nothing, and nor does any patch of a mod that
///     <see cref="GameplayMods"/> leaves out.
/// </summary>
internal static class OtherMods
{
    /// <summary>
    ///     How many methods the search through one patch may read. Past it, the patch counts as a change.
    /// </summary>
    private const int MAX_METHODS = 2_000;

    /// <summary>
    ///     How many different states a mod's patches may hand on before nobody follows them any further.
    /// </summary>
    private const int MAX_WAYS = 16;

    /// <summary>
    ///     Tells whether two ways through the same patches have handed on the same states.
    /// </summary>
    private static readonly IEqualityComparer<ImmutableDictionary<Type, object?>> sameStates
        = EqualityComparer<ImmutableDictionary<Type, object?>>.Create(
            (one, other) => one!.Count == other!.Count && one.All(other.Contains),
            s => s.Count
        );

    private static readonly Assembly game = typeof(AbstractModel).Assembly;

    /// <summary>
    ///     What the game's commands and turns run, beside the methods of their own classes.
    /// </summary>
    private static readonly HashSet<Type> engine = [typeof(Hook), typeof(Creature), typeof(OrbQueue), typeof(OrbCmd)];

    /// <summary>
    ///     What the forecast runs itself, with every patch on it, or asks about by itself wherever it
    ///     happens in the round.
    /// </summary>
    private static readonly HashSet<string> apart =
    [
        nameof(Creature.TakeTurn), nameof(CreatureCmd.Damage), nameof(CreatureCmd.GainBlock),
        nameof(CreatureCmd.Heal), nameof(CreatureCmd.Kill), nameof(Hook.ModifyDamage), nameof(Hook.ModifyHpLost),
        nameof(Hook.ModifyBlock), nameof(Hook.ModifyPreBlockDamageTarget), nameof(Hook.ModifyUnblockedDamageTarget),
        nameof(Hook.ModifyPowerAmountGiven), nameof(Hook.ModifyPowerAmountReceived), nameof(Hook.ModifyOrbValue),
        nameof(Hook.ShouldAllowHitting), nameof(Hook.BeforeCardPlayed), nameof(Hook.AfterCardPlayed),
        "GetResultLocationForCardPlay",
        nameof(CardModel.GetKeywordsWithSources),
        // The players' next turn comes after the forecast's end.
        "SetupPlayerTurn", "RunAutoPrePlayPhase", nameof(OrbQueue.AfterTurnStart),
    ];

    /// <summary>
    ///     What the game runs for a card that a player plays from their hand, before the card does
    ///     anything.
    /// </summary>
    private static readonly IReadOnlyList<MethodInfo> playStarts =
    [
        AccessTools.Method(typeof(CardModel), nameof(CardModel.OnPlayWrapper)),
        AccessTools.Method(typeof(CardPileCmd), nameof(CardPileCmd.AddDuringManualCardPlay)),
        AccessTools.Method(typeof(Hook), nameof(Hook.BeforeCardPlayed)),
    ];

    private static readonly ConcurrentDictionary<MethodBase, IReadOnlyList<MethodBase>> behind = new();
    private static readonly ConcurrentDictionary<MethodBase, IReadOnlyList<IReadOnlyList<Patch>>> doubts = new();
    private static readonly ConcurrentDictionary<MethodBase, Code> codes = new();
    private static readonly ConcurrentDictionary<MethodBase, IReadOnlyList<MethodInfo>> patches = new();
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyList<Type>> types = new();

    /// <summary>
    ///     The empty fields that some code was found to do nothing with. A mod can fill one in later.
    /// </summary>
    private static readonly ConcurrentDictionary<FieldInfo, bool> unanswered = new();

    private static readonly WeakReference<ICombatState?> fight = new(null);

    /// <summary>
    ///     Whether any patch has been read since the mods last changed.
    /// </summary>
    internal static bool HasRead => !patches.IsEmpty || !doubts.IsEmpty;

    /// <summary>
    ///     Looks for patches that mods have made since the last fight, and is sure about which mods count.
    /// </summary>
    public static void Refresh(ICombatState combat)
    {
        LookAgain(combat);
        if (GameplayMods.Settle())
            Forget();
    }

    /// <summary>
    ///     Looks for patches that mods have made since the last fight, as another is set up.
    /// </summary>
    public static void LookAgain(ICombatState combat)
    {
        if (fight.TryGetTarget(out ICombatState? last) && last == combat)
            return;

        fight.SetTarget(combat);
        CallScopes.Forget();
        if (GameplayMods.Refresh()
            || unanswered.Keys.Any(f => StaticFields.Read(f) is not null)
            || !patches.All(p => PatchesOn(p.Key).SequenceEqual(p.Value)))
            Forget();
    }

    /// <summary>
    ///     Looks at which mods are there, and logs those that change gameplay.
    /// </summary>
    public static void StartRun()
    {
        if (GameplayMods.Refresh())
            Forget();

        _ = Task.Run(() => ModEntry.Failsafe.Attempt(GameplayMods.Announce));
    }

    private static void Forget()
    {
        patches.Clear();
        doubts.Clear();
        codes.Clear();
        unanswered.Clear();
        CallScopes.Forget();
        ModelCode.Forget();
        KnownAnswers.Forget();
    }

    /// <summary>
    ///     Whether another mod changes what a call to <paramref name="method"/> does in this fight. Its
    ///     patches don't when they find nothing to do for these <paramref name="arguments"/>.
    /// </summary>
    /// <param name="method">The method called.</param>
    /// <param name="arguments">
    ///     The object the method is called on, if it has one, and then its arguments.
    /// </param>
    /// <param name="card">
    ///     The card being played, or <see langword="null"/> when no card is behind the call.
    /// </param>
    /// <param name="at">Where the code makes the call.</param>
    /// <param name="about">
    ///     The creature to ask about when the call names none.
    /// </param>
    public static bool Change(
        MethodBase method,
        IReadOnlyList<object?> arguments,
        CardModel? card,
        ITracePoint at,
        Creature? about = null
    )
    {
        if (!GameplayMods.Any)
            return false;

        IReadOnlyList<IReadOnlyList<Patch>> found = doubts.GetOrAdd(method, Doubts);
        // Few methods have a patch, and what the lambdas in AnyActs hold is only made for those.
        if (found.Count == 0 || !AnyActs(found, method, arguments, card, at, about))
            return false;

        ForecastLog.FindsChange(method);
        return true;
    }

    /// <summary>
    ///     Returns what other mods have written down by the time <paramref name="card"/> does anything, once
    ///     a player plays it from their hand. Nobody follows what it is, so it can hold anything.
    /// </summary>
    /// <param name="card">The card being played.</param>
    /// <param name="argumentsFor">
    ///     Returns what a method is called with, as <see cref="Change"/> takes it.
    /// </param>
    /// <param name="at">Where the play begins.</param>
    public static Trace NotesOnPlay(
        CardModel card,
        Func<MethodInfo, IReadOnlyList<object?>> argumentsFor,
        ITracePoint at
    )
    {
        Trace notes = new(at.Steps, null, at.Memory);

        foreach (MethodInfo start in GameplayMods.Any ? playStarts : [])
        {
            Situation now = new(start, argumentsFor(start), card.Owner.Creature, card, at, CodeTracer.Unknown);
            Dictionary<Type, object?> states = new();

            foreach (Patch patch in PatchesBehind(start)
                         .Where(p => p.Method is not null && CodeOf(p.Method).Notes.Count > 0))
            {
                notes = PassBy(patch.Method!, patch.On, now, states, notes)
                    ?? notes.Forget(CodeOf(patch.Method!).Notes);
            }

            Forgets(ref notes, null, now);
        }

        return notes;
    }

    /// <summary>
    ///     Whether another mod's patches do more, when <paramref name="method"/> is called with
    ///     <paramref name="arguments"/>, than change what the call itself does, or how much of it.
    /// </summary>
    public static bool Act(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return GameplayMods.Any
            && doubts.GetOrAdd(method, Doubts) is
            {
                Count: > 0,
            } found
            && AnyActs(found, method, arguments, null, at, null, true);
    }

    /// <summary>
    ///     Whether any of the mods' <paramref name="patches"/> does something in a call. See
    ///     <see cref="Change"/>.
    /// </summary>
    private static bool AnyActs(
        IReadOnlyList<IReadOnlyList<Patch>> patches,
        MethodBase method,
        IReadOnlyList<object?> arguments,
        CardModel? card,
        ITracePoint at,
        Creature? about,
        bool canChangeCall = false
    )
    {
        return at
            .LookAll(() => CreaturesOf(method, arguments, card, about))
            .Any(c => patches.Any(mod => at
                    .LookAll(() => OrbsAround(c, mod))
                    .Select(orbs => new Situation(method, arguments, c, card, at, orbs))
                    .Any(now => canChangeCall ? !OnlyChangeCall(mod, now) : PassBy(mod, now) is null)
                )
            );
    }

    /// <summary>
    ///     Whether no patch around a call has filled in <paramref name="scope"/> by then, which a mod keeps
    ///     for the length of a call. <paramref name="isAnswer"/> says that the call may come from inside one
    ///     of the game's commands.
    /// </summary>
    public static bool IsUnset(FieldInfo scope, ICombatState? combat, bool isAnswer, ITracePoint at)
    {
        return combat is not null
            && CallScopes.Of(scope) is
                { } filling
            && !(isAnswer && filling.InCommands)
            && at
                .LookAll(() => combat.Creatures)
                .All(c => filling.Around.All(on => LeavesUnset(scope, on, (Creature)c!, at)));
    }

    /// <summary>
    ///     Whether the patches on <paramref name="around"/> leave <paramref name="scope"/> alone when the
    ///     game calls it for <paramref name="creature"/>.
    /// </summary>
    private static bool LeavesUnset(FieldInfo scope, MethodBase around, Creature creature, ITracePoint at)
    {
        List<Patch> there = PatchesOn(around)
            .Where(p => p.Module == scope.Module)
            .Select(p => new Patch(around, p.ReturnType == typeof(IEnumerable<CodeInstruction>) ? null : p, p.Module))
            .ToList();
        IEnumerable<object?> arguments = around.GetParameters().Select(_ => CodeTracer.Unknown);
        Trace held = new(at.Steps, null, at.Memory);

        if (!around.IsStatic)
        {
            Stub called = new(around.DeclaringType);
            arguments = arguments.Prepend(called);
            if (AccessTools.Field(around.DeclaringType, "_owner") is
                { } owner)
                held = held.With(called, owner.Name, owner.FieldType == typeof(Creature) ? creature : creature.Player);
        }

        Situation now = new(around, arguments.ToList(), creature, null, at, CodeTracer.Unknown);
        return PassBy(there, now, held) is
            { } left
            && !left.Memory.Keys.Any(k => scope.Equals(k.Name));
    }

    /// <summary>
    ///     Returns the names of the mods whose patches may change what <paramref name="method"/> does.
    /// </summary>
    public static IEnumerable<string> NamesOn(MethodBase method)
    {
        return doubts.GetOrAdd(method, Doubts).Select(mod => GameplayMods.NameOf(mod[0].Mod.Assembly)).Distinct();
    }

    /// <summary>
    ///     Returns the patches that may change what <paramref name="method"/> does. A change to the code
    ///     itself has no method of its own.
    /// </summary>
    public static IEnumerable<MethodInfo?> On(MethodBase method)
    {
        return GameplayMods.Any ? doubts.GetOrAdd(method, Doubts).SelectMany(mod => mod.Select(p => p.Method)) : [];
    }

    /// <summary>
    ///     Whether <paramref name="patch"/>, or anything it may lead to in the mods, does something to the
    ///     game in any other way than a call that <paramref name="isKnown"/>, or changes an answer that the
    ///     game goes by.
    /// </summary>
    public static bool ActsBeyond(MethodInfo patch, Func<MethodBase, bool> isKnown)
    {
        return patch.GetParameters().Any(IsAnswer)
            || CodeSearch.Reaches(patch, MAX_METHODS, (method, code) => ActsOnGame(method, code, isKnown), Into);

        // Another number or filter for what the game's own code does reaches nobody else.
        static bool IsAnswer(ParameterInfo parameter)
        {
            Type type = parameter.ParameterType;
            return parameter.Name == "__args"
                || parameter.Name!.StartsWith("___", StringComparison.Ordinal)
                || (type.IsByRef
                    && !KeepsResult(parameter)
                    && (parameter.Name == "__result" || SystemCalls.Holds(type.GetElementType()!)
                        || BelongsToFight(type.GetElementType()!)));
        }
    }

    /// <summary>
    ///     Whether a gameplay mod has any patch on <paramref name="method"/>.
    /// </summary>
    public static bool IsPatched(MethodBase method)
    {
        return GameplayMods.Any && PatchesOn(method).Count > 0;
    }

    /// <summary>
    ///     Returns the orbs that a mod's <paramref name="patches"/> can be about for a
    ///     <paramref name="creature"/>. The orbs of every player reach a monster. A mod that doesn't patch
    ///     them is asked once.
    /// </summary>
    private static IEnumerable<object?> OrbsAround(object? creature, IReadOnlyList<Patch> patches)
    {
        return creature is Creature
            {
                CombatState:
                { } combat,
            } asked
            && patches.Any(p => p.On.DeclaringType == typeof(OrbQueue))
                ? combat
                    .Players.Where(p => asked.Player is null || p == asked.Player)
                    .Select(p => p.PlayerCombatState?.OrbQueue)
                : [CodeTracer.Unknown];
    }

    /// <summary>
    ///     Returns the patches on <paramref name="method"/>, and on what it runs that no trace follows,
    ///     for each mod that has one there which isn't harmless whatever the fight. A harmless one counts
    ///     too when the others can read what it writes down.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<Patch>> Doubts(MethodBase method)
    {
        if (method.DeclaringType is null || CardVocabulary.OnlyShows(method))
            return [];

        try
        {
            return PatchesBehind(method)
                .GroupBy(p => p.Mod)
                .Select(mod => Deciding(mod.ToList(), method))
                .Where(mod => mod.Count > 0)
                .ToList();
        }
        catch (Exception ex)
        {
            // A patch made for another version of the game can name members this one lacks.
            Log.Warn(
                $"[VanillaPlusUI] Couldn't read the patches on {method.DeclaringType.Name}.{method.Name}: {ex.Message}"
            );
            ModEntry.Reports.Tell(ex);
            return [[new Patch(method, null, method.Module)]];
        }
    }

    /// <summary>
    ///     Returns the patches of every mod on <paramref name="method"/>, and on what it runs that no trace
    ///     follows, in the order they run.
    /// </summary>
    private static IEnumerable<Patch> PatchesBehind(MethodBase method)
    {
        return behind
            .GetOrAdd(method, Behind)
            .SelectMany(m => patches
                .GetOrAdd(m, PatchesOn)
                .SelectMany(p =>
                    p.ReturnType != typeof(IEnumerable<CodeInstruction>)
                        ? [new Patch(m, p, p.Module)]
                        : CallsAdded(m, p)?.Select(c => new Patch(m, c, p.Module)) ?? [new Patch(m, null, p.Module)]
                )
            )
            .Distinct();
    }

    /// <summary>
    ///     Returns those of a mod's <paramref name="patches"/> that may do something when the game calls
    ///     <paramref name="method"/>, and those that write what these read. A call to one hook of a model
    ///     runs none of the patches on its others.
    /// </summary>
    private static IReadOnlyList<Patch> Deciding(IReadOnlyList<Patch> patches, MethodBase method)
    {
        // Nothing reads around a change to the code itself, so such a mod needs no more to be in doubt.
        if (patches.Any(p => p.Method is null))
            return patches;

        HashSet<Patch> deciding = [.. patches.Where(p => !IsHarmless(p.Method!) && !IsApart(p.On, method))];
        int count;

        do
        {
            count = deciding.Count;
            List<Code> readers = deciding.Select(p => CodeOf(p.Method!)).ToList();
            HashSet<FieldInfo> read = [.. readers.SelectMany(c => c.Fields)];
            // The patches of one class hand each other their state.
            HashSet<Type?> owners = [.. deciding.Select(p => p.Method!.DeclaringType)];
            deciding.UnionWith(
                patches.Where(p => readers.Any(c => !c.IsRead)
                    || owners.Contains(p.Method!.DeclaringType)
                    || CodeOf(p.Method!).Notes.Overlaps(read)
                )
            );
        } while (deciding.Count > count);

        return patches.Where(deciding.Contains).ToList();
    }

    /// <summary>
    ///     Whether <paramref name="method"/> is a hook of a model, and <paramref name="patched"/> belongs to
    ///     another one that somebody else asks about. Nobody asks about a stage, because the forecast runs
    ///     it. A model that inherits the hook has its own copy of the same method.
    /// </summary>
    private static bool IsApart(MethodBase patched, MethodBase method)
    {
        return IsHook(method)
            && !patched.HasSameMetadataDefinitionAs(method)
            && patched != Instruction.BodyOf(method)
            && !(patched is MethodInfo other && ModelCode.IsStage(other));
    }

    private static bool IsHook(MethodBase called)
    {
        return called is MethodInfo
            {
                IsVirtual: true,
            } hook
            && hook.GetBaseDefinition().DeclaringType == typeof(AbstractModel);
    }

    /// <summary>
    ///     Returns the patches of gameplay mods on <paramref name="method"/>, in the order they run.
    /// </summary>
    internal static IReadOnlyList<MethodInfo> PatchesOn(MethodBase method)
    {
        return Harmony.GetPatchInfo(method) is
            { } info
            ? new[] { info.Transpilers, info.Prefixes, info.Postfixes, info.Finalizers }
                .SelectMany(kind => PatchProcessor.GetSortedPatchMethods(method, kind.ToArray()))
                .Where(GameplayMods.Counts)
                .ToList()
            : [];
    }

    /// <summary>
    ///     Returns <paramref name="method"/>, and when it is one of the game's commands or turns,
    ///     everything of the game's own that it runs. A hook of a model comes with the model's others,
    ///     because a patch on one can write down what a patch on the next reads.
    /// </summary>
    private static IReadOnlyList<MethodBase> Behind(MethodBase method)
    {
        Type own = method.DeclaringType!;
        HashSet<MethodBase> found =
        [
            method,
            .. IsHook(method)
                ? AccessTools.GetDeclaredMethods(own).Where(m => IsHook(m) && !ModelCode.NextTurn.Contains(m.Name))
                : [],
        ];

        if (own.Namespace == typeof(CreatureCmd).Namespace
            || own == typeof(CombatManager)
            || own == typeof(AttackCommand)
            || engine.Contains(own)
            || method.Name == nameof(CardModel.OnPlayWrapper))
        {
            Queue<MethodBase> unread = new(found);

            while (unread.TryDequeue(out MethodBase? next))
            {
                foreach (MethodBase called in Instruction
                             .Read(Instruction.BodyOf(next))
                             .Select(i => i.Operand)
                             .OfType<MethodBase>()
                             .Select(Definition)
                             .Where(m => IsRun(m.DeclaringType)
                                 && !(m.IsSpecialName && m.DeclaringType == typeof(CardModel))
                                 && !CardVocabulary.OnlyShows(m)
                                 && (m.Name == method.Name || !apart.Contains(m.Name))
                             )
                             .Where(found.Add))
                    unread.Enqueue(called);
            }
        }

        return found.SelectMany(m => new[] { m, Instruction.BodyOf(m) }).Distinct().ToList();

        // Harmony patches a generic method by its definition.
        static MethodBase Definition(MethodBase called)
        {
            return called is MethodInfo
            {
                IsGenericMethod: true,
            } generic
                ? generic.GetGenericMethodDefinition()
                : called;
        }

        bool IsRun(Type? type)
        {
            return type is not null && (type == own || engine.Contains(type) || IsRun(type.DeclaringType));
        }
    }

    /// <summary>
    ///     Whether <paramref name="patch"/> leaves the fight alone whatever it is given. It may keep its
    ///     own notes, and it may wait for the task that a method returns.
    /// </summary>
    private static bool IsHarmless(MethodInfo patch)
    {
        ParameterInfo[] parameters = patch.GetParameters();
        return patch.ReturnType != typeof(bool)
            && !PassesOn(patch)
            && parameters.All(p => p.ParameterType.IsByRef
                ? KeepsResult(p)
                // Harmony hands over a private list by its name.
                : !(p.Name!.StartsWith("___", StringComparison.Ordinal) && SystemCalls.Holds(p.ParameterType))
            )
            && !(parameters.Any(p => p.Name == "__args")
                && Instruction.Read(patch).Any(i => i.Op == OpCodes.Stelem_Ref))
            && NotesOf(patch) is not null;
    }

    /// <summary>
    ///     Whether what the game goes on with is what <paramref name="patch"/> makes of its first argument.
    /// </summary>
    private static bool PassesOn(MethodInfo patch)
    {
        return patch.ReturnType != typeof(void)
            && patch.ReturnType != typeof(Exception)
            && patch.ReturnType == patch.GetParameters().FirstOrDefault()?.ParameterType;
    }

    /// <summary>
    ///     Whether a patch can only write its own notes through <paramref name="parameter"/>, or put
    ///     another task around the one a method returned.
    /// </summary>
    private static bool KeepsResult(ParameterInfo parameter)
    {
        return parameter.Name == "__state"
            || (parameter.Name == "__result" && parameter.ParameterType.GetElementType()!.IsAssignableTo(typeof(Task)));
    }

    /// <summary>
    ///     Returns the fields that the code of a mod's <paramref name="method"/>, or anything it may lead
    ///     to in the mods, can write to, or <see langword="null"/> when that code does something to the
    ///     game that isn't just for show.
    /// </summary>
    public static IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
    {
        return KnowsGame(method.DeclaringType!.Assembly)
            && CodeOf(method) is
            {
                IsRead: true, Acts: false,
            } code
                ? code.Notes
                : null;
    }

    private static Code CodeOf(MethodBase method)
    {
        return codes.GetOrAdd(
            method,
            static method =>
            {
                HashSet<FieldInfo> fields = [];
                HashSet<FieldInfo> notes = [];
                bool acts = false;
                bool isRead = !CodeSearch.Reaches(method, MAX_METHODS, Note, Into);
                return new Code(isRead, acts, fields, notes);

                bool Note(MethodBase next, IReadOnlyList<Instruction> code)
                {
                    acts |= ActsOnGame(next, code);

                    foreach (Instruction instruction in code)
                    {
                        if (instruction.Operand is not FieldInfo field || !KnowsGame(field.DeclaringType!.Assembly))
                            continue;

                        fields.Add(field);
                        if (instruction.Op.Name!.StartsWith("st", StringComparison.Ordinal)
                            || instruction.Op.Name.EndsWith('a')
                            || !StaysTheSame(field.FieldType))
                            notes.Add(field);
                    }

                    return false;
                }
            }
        );

        // What an object of a mod's own class holds is in fields of its own. A list has none to see.
        static bool StaysTheSame(Type type)
        {
            return type.IsValueType
                || type == typeof(string)
                || type.IsAssignableTo(typeof(Delegate))
                || type.IsAssignableTo(typeof(MemberInfo))
                || (KnowsGame(type.Assembly) && type.IsClass);
        }
    }

    /// <summary>
    ///     Whether the <paramref name="code"/> of <paramref name="method"/> does something to the game that
    ///     isn't only for show. A method it calls for an answer counts as only giving one, and one that
    ///     <paramref name="isKnown"/> doesn't count.
    /// </summary>
    public static bool ActsOnGame(
        MethodBase method,
        IReadOnlyList<Instruction> code,
        Func<MethodBase, bool>? isKnown = null
    )
    {
        // A field the code asks Harmony for a reference to can be written without its name showing up.
        bool refers = code.Any(i => i.Operand is MethodBase
            {
                DeclaringType.Name: var name,
            }
            && name.StartsWith("FieldRef", StringComparison.Ordinal)
        );
        // .NET can fill in a method without code that reaches a private member of what it is given.
        bool isAccessor = method.IsDefined(typeof(UnsafeAccessorAttribute))
            && method.GetParameters().Any(p => BelongsToFight(p.ParameterType));
        // Whoever filled the field in knows what it runs.
        bool runs = code.Any(i => i.Operand is MethodInfo
            {
                Name: "Invoke", DeclaringType: var kind,
            }
            && kind!.IsAssignableTo(typeof(Delegate))
            && code.Any(f =>
                f.Operand is FieldInfo field
                && field.FieldType == kind
                && !field.DeclaringType!.Name.StartsWith('<')
                && !IsUnanswered(field)
            )
        );
        return isAccessor
            || (runs && !ReflectsOnShow(code))
            || code.Any(i => i.Operand switch
                {
                    FieldInfo field => BelongsToFight(field)
                        && (i.Op == OpCodes.Stfld || i.Op == OpCodes.Stsfld || SystemCalls.Holds(field.FieldType)),
                    MethodBase called when IsReflection(called) => !ReflectsOnShow(code),
                    MethodInfo called => BelongsToFight(called)
                        && !CardVocabulary.OnlyShows(called)
                        // What returns nothing is there for what it does.
                        && (called.ReturnType == typeof(void) || called.ReturnType.IsAssignableTo(typeof(Task)))
                        && !called.Name.StartsWith("add_", StringComparison.Ordinal)
                        && !called.Name.StartsWith("remove_", StringComparison.Ordinal)
                        // The game lets nothing that has an owner change it, so this is for something new.
                        && called.Name != "set_Owner"
                        && isKnown?.Invoke(called) != true,
                    _ => refers && i.Op.Name!.StartsWith("st", StringComparison.Ordinal) && i.Op.Name.Contains("ind"),
                }
            );
    }

    /// <summary>
    ///     Whether <paramref name="field"/> is a mod's place for a method that answers a question, and is
    ///     empty. <see cref="LookAgain"/> asks again whether it still is.
    /// </summary>
    private static bool IsUnanswered(FieldInfo field)
    {
        Type answer = field.FieldType.GetMethod("Invoke")!.ReturnType;
        if (!field.IsStatic
            || !KnowsGame(field.DeclaringType!.Assembly)
            || answer == typeof(void)
            || answer.IsAssignableTo(typeof(Task))
            || StaticFields.Read(field) is not null)
            return false;

        unanswered[field] = true;
        return true;
    }

    /// <summary>
    ///     Whether a call sets a member, or runs a method, that only the live objects can name.
    /// </summary>
    private static bool IsReflection(MethodBase method)
    {
        return method.Name is "SetValue" or "Invoke" or "CreateDelegate"
            && method.DeclaringType?.Namespace is "System.Reflection" or "HarmonyLib";
    }

    /// <summary>
    ///     Whether every member that <paramref name="code"/> can reach through reflection is known, and
    ///     only shows something. A mod keeps such members in static fields.
    /// </summary>
    private static bool ReflectsOnShow(IEnumerable<Instruction> code)
    {
        List<object?> members = code
            .Where(i => i.Op == OpCodes.Ldsfld && ((FieldInfo)i.Operand!).FieldType.IsAssignableTo(typeof(MemberInfo)))
            .Select(i => StaticFields.Read((FieldInfo)i.Operand!))
            .ToList();
        return members.Count > 0 && members.All(m => m is MemberInfo member && !BelongsToFight(member));
    }

    private static bool BelongsToFight(MemberInfo member)
    {
        return BelongsToFight(member.DeclaringType!);
    }

    private static bool BelongsToFight(Type type)
    {
        return type.Assembly == game && !CardVocabulary.OnlyShows(type);
    }

    /// <summary>
    ///     Returns every version of <paramref name="called"/> that a mod has.
    /// </summary>
    private static IEnumerable<MethodBase> Into(MethodBase called)
    {
        Type? type = called.DeclaringType;
        if (type is null || !KnowsGame(type.Assembly))
            return [];

        return called is MethodInfo
        {
            IsVirtual: true, IsFinal: false,
        } open
            ? TypesOf(type.Assembly).Where(t => t.IsAssignableTo(type)).Select(t => VersionIn(t, open)).Prepend(called)
            : [called];
    }

    private static MethodBase VersionIn(Type type, MethodInfo called)
    {
        if (called.DeclaringType!.IsInterface)
        {
            InterfaceMapping map = type.GetInterfaceMap(called.DeclaringType);
            return map.TargetMethods[Array.IndexOf(map.InterfaceMethods, called)];
        }

        MethodInfo declared = called.GetBaseDefinition();
        return type
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.GetBaseDefinition() == declared)
            ?? called;
    }

    /// <summary>
    ///     Whether <paramref name="assembly"/> is a mod, which can act on the fight. A library that
    ///     doesn't name the game can't.
    /// </summary>
    private static bool KnowsGame(Assembly assembly)
    {
        return TypesOf(assembly).Count > 0;
    }

    /// <summary>
    ///     Returns the classes of a mod, or an empty list for any other assembly.
    /// </summary>
    private static IReadOnlyList<Type> TypesOf(Assembly assembly)
    {
        return types.GetOrAdd(
            assembly,
            static a => a.GetReferencedAssemblies().Any(r => r.Name == game.GetName().Name)
                ? AccessTools
                    .GetTypesFromAssembly(a)
                    .Where(t => t is
                        {
                            IsInterface: false, ContainsGenericParameters: false,
                        }
                    )
                    .ToList()
                : []
        );
    }

    /// <summary>
    ///     Returns the methods that <paramref name="patch"/>, which rewrites the code of
    ///     <paramref name="method"/>, makes it call and that may do something, or <see langword="null"/>
    ///     when it changes more. Taking out calls that only show something changes nothing. What the game
    ///     tells its listeners through may ask a mod which of them to tell. A call can also take the value
    ///     that the code was about to use, and hand back another.
    /// </summary>
    private static IReadOnlyList<MethodInfo>? CallsAdded(MethodBase method, MethodInfo patch)
    {
        // Each patch rewrites what those before it left, which can be the work of other mods.
        int earlier = PatchProcessor
            .GetSortedPatchMethods(method, Harmony.GetPatchInfo(method)!.Transpilers.ToArray())
            .IndexOf(patch);
        bool tells = method.DeclaringType == typeof(Hook) || method.DeclaringType!.DeclaringType == typeof(Hook);
        List<CodeInstruction> old = PatchProcessor.GetCurrentInstructions(method, earlier);
        List<CodeInstruction> code = PatchProcessor.GetCurrentInstructions(method, earlier + 1);
        List<object> before = old.Select(Essence).OfType<object>().ToList();
        List<object> after = code.Select(Essence).OfType<object>().ToList();
        // While the code puts nothing else aside, whatever such a call hands back goes where the value went.
        bool keepsPlaces = old.Count(MovesValue) == code.Count(MovesValue);
        List<object> added = Without(after, before)
            .Where(o => o is MethodInfo call
                ? !CardVocabulary.OnlyShows(call)
                && !(BelongsToFight(call) && call.IsSpecialName && call.Name.StartsWith("get_", StringComparison.Ordinal))
                && (!tells || BelongsToFight(call) || KnowsGame(call.DeclaringType!.Assembly))
                : !tells
            )
            .ToList();

        // How a player's next hand and energy come about reaches no number, unless a command is behind it.
        if (method.DeclaringType!.Name.StartsWith("<SetupPlayerTurn>", StringComparison.Ordinal))
            return Without(before, after).Concat(added).OfType<MethodBase>().Any(Commands) ? null : [];

        return Without(before, after).All(o => o is MethodBase gone && CardVocabulary.OnlyShows(gone))
            && added.All(o => o is MethodInfo call
                && KnowsGame(call.DeclaringType!.Assembly)
                && (tells || call.ReturnType == typeof(void) || (keepsPlaces && PassesOn(call)))
                && call.GetParameters().All(p => !p.ParameterType.IsByRef)
            )
                ? added.Cast<MethodInfo>().Where(c => NotesOf(c) is null || (!tells && PassesOn(c))).ToList()
                : null;

        static bool MovesValue(CodeInstruction instruction)
        {
            return instruction.opcode.Name!.Split('.')[0] is "stloc" or "starg" or "stobj" or "stind" or "stelem" or "pop"
                or "dup";
        }

        static bool Commands(MethodBase call)
        {
            return CodeSearch.Reaches(
                call,
                MAX_METHODS,
                (next, code) => code
                    .Select(i => i.Operand)
                    .OfType<MethodBase>()
                    .Append(next)
                    .Any(m => m.DeclaringType == typeof(Hook)
                        || m.DeclaringType?.Namespace == typeof(CreatureCmd).Namespace
                        || (m.DeclaringType == typeof(Creature) && !m.Name.StartsWith("get_", StringComparison.Ordinal))
                        || (IsReflection(m) && !RefersToPile(m.DeclaringType!))
                    ),
                Into
            );
        }

        static bool RefersToPile(Type reference)
        {
            return reference.IsGenericType
                && reference.GetGenericArguments() is [var holder, _]
                && (holder == typeof(CardPile) || SystemCalls.Holds(holder));
        }

        static List<object> Without(IEnumerable<object> all, IEnumerable<object> taken)
        {
            List<object> left = all.ToList();
            foreach (object item in taken)
                left.Remove(item);

            return left;
        }
    }

    /// <summary>
    ///     Returns what an instruction does that code around it can't do without a trace, such as the
    ///     method it calls or the number it holds, or <see langword="null"/> for one that only moves
    ///     values about.
    /// </summary>
    private static object? Essence(CodeInstruction instruction)
    {
        string name = instruction.opcode.Name!.Replace(".s", "");
        return instruction.opcode.FlowControl switch
        {
            FlowControl.Call => instruction.operand,
            FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw => name,
            _ when name.StartsWith("ldc", StringComparison.Ordinal) => (name, instruction.operand),
            _ when name.StartsWith("stfld", StringComparison.Ordinal)
                || name.StartsWith("stsfld", StringComparison.Ordinal) => (name, instruction.operand),
            _ when name.Split('.')[0] is "add" or "sub" or "mul" or "div" or "neg" or "not" or "and" or "or" or "xor"
                or "ceq" or "cgt" or "clt" => name,
            _ => null,
        };
    }

    /// <summary>
    ///     Returns the creatures that a call to <paramref name="method"/> is for, or a lone
    ///     <see cref="CodeTracer.Unknown"/> when it doesn't say.
    /// </summary>
    private static IEnumerable<object?> CreaturesOf(
        MethodBase method,
        IReadOnlyList<object?> arguments,
        CardModel? card,
        Creature? about
    )
    {
        // A card is its owner's, whatever it is played on.
        ParameterInfo? named = arguments.FirstOrDefault() is CardModel
            ? null
            : Array.Find(method.GetParameters(), p => p.Name is "target" or "targets" or "creature" or "creatures");
        object? value = named is null
            ? arguments.Select(HolderOf).FirstOrDefault(c => c is not null)
            : arguments[(named.Position + arguments.Count) - method.GetParameters().Length];
        return value switch
        {
            Creature or AnyCreature => [value],
            Crowd crowd => [crowd.Each],
            CardTarget group when group == CardTarget.EveryEnemy && card is not null => card.CombatState!.Enemies,
            object?[] targets => targets,
            IEnumerable<Creature> targets => targets,
            _ => [about ?? (named is null ? card?.Owner.Creature : null) ?? CodeTracer.Unknown],
        };

        static Creature? HolderOf(object? argument)
        {
            return argument switch
            {
                Creature creature => creature,
                Player player => player.Creature,
                AbstractModel
                {
                    IsMutable: true,
                } model => FightCode.HolderOf(model),
                _ => null,
            };
        }
    }

    /// <summary>
    ///     Returns what a mod's <paramref name="patches"/> leave in <paramref name="now"/>, or
    ///     <see langword="null"/> when one does something, or keeps the game's own code from running. What
    ///     they write down for each other can hold anything by the time they run again.
    /// </summary>
    private static Trace? PassBy(IReadOnlyList<Patch> patches, Situation now, Trace? from = null)
    {
        while (true)
        {
            Trace? last = from;
            MethodBase? on = null;
            Dictionary<Type, object?> states = new();

            // The patches on one method come one after another.
            foreach (Patch patch in patches)
            {
                // Harmony hands what one patch of a class puts in its state to the next on the same method.
                if (patch.On != on)
                    states.Clear();

                on = patch.On;
                Trace? next = patch.Method is null
                    ? null
                    : PassBy(patch.Method, on, now, states, last) ?? NotesApart(patch.Method, on, now, last);

                if (next is null)
                {
                    ForecastLog.Meets(patch.Method, on);
                    return null;
                }

                last = next;
            }

            last ??= new Trace(now.At.Steps, null, now.At.Memory);
            if (!Forgets(ref last, from, now))
                return last;

            from = last;
        }
    }

    /// <summary>
    ///     Returns <paramref name="from"/> with what <paramref name="patch"/> may have written down in an
    ///     earlier hook, or <see langword="null"/> when that can't be read or <paramref name="on"/> isn't
    ///     another hook of the same model. This call leaves out whatever else the patch does there.
    /// </summary>
    private static Trace? NotesApart(MethodInfo patch, MethodBase on, Situation now, Trace? from)
    {
        return IsApart(on, now.Called)
            && CodeOf(patch) is
            {
                IsRead: true,
            } code
                ? (from ?? new Trace(now.At.Steps, null, now.At.Memory)).Forget(code.Notes)
                : null;
    }

    /// <summary>
    ///     Makes unknown in <paramref name="last"/> what a mod's patches have noted since
    ///     <paramref name="from"/>, and returns whether that is anything new.
    /// </summary>
    private static bool Forgets(ref Trace last, Trace? from, Situation now)
    {
        Dictionary<(object Holder, object Name), object?> notes = last
            .Memory.Where(m => m.Key.Name is FieldInfo field
                && Before(m.Key.Holder, field) is var before
                && before != CodeTracer.Unknown
                && !Equals(before, m.Value)
            )
            .ToDictionary(m => m.Key, m => m.Value is Stub ? m.Value : (object?)CodeTracer.Unknown);
        last = last with { Memory = last.Memory.SetItems(notes) };
        return notes.Count > 0;

        object? Before(object holder, FieldInfo field)
        {
            return from?.Memory.TryGetValue((holder, field), out object? noted) == true
                || now.At.Memory.TryGetValue((holder, field), out noted) ? noted :
                ReferenceEquals(holder, CodeTracer.Anything) ? null :
                holder is Stub ? CodeTracer.Unknown : now.At.Look(
                    holder,
                    field,
                    () => Reads.Find(holder, field)
                );
        }
    }

    /// <summary>
    ///     Whether a mod's <paramref name="patches"/> do nothing to the fight in <paramref name="now"/> but
    ///     change the call itself. A patch can hand a state to the next of its class on the same method,
    ///     and each way through it can hand on a different one. So this follows every way apart.
    /// </summary>
    private static bool OnlyChangeCall(IReadOnlyList<Patch> patches, Situation now)
    {
        Trace? from = null;

        while (true)
        {
            List<(Trace? After, ImmutableDictionary<Type, object?> States)> ways
                = [(from, ImmutableDictionary<Type, object?>.Empty)];

            for (int i = 0; i < patches.Count; i++)
            {
                Patch patch = patches[i];
                Type? owner = patch.Method?.DeclaringType;
                bool handsOn = patches.Skip(i + 1).Any(p => p.On == patch.On && p.Method?.DeclaringType == owner);
                List<(Trace? After, ImmutableDictionary<Type, object?> States)> next = [];

                foreach ((Trace? after, ImmutableDictionary<Type, object?> states) in ways)
                {
                    if (patch.Method is null
                        || Ways(patch.Method, patch.On, now, states.GetValueOrDefault(owner!), after) is not
                            { } ends)
                    {
                        ForecastLog.Meets(patch.Method, patch.On);
                        return false;
                    }

                    next.AddRange(
                        ends.Select(e => (e.After, handsOn ? states.SetItem(owner!, e.State) : states.Remove(owner!)))
                    );
                }

                ways = next
                    .GroupBy(w => w.States, sameStates)
                    .Select(g => (g.Select(w => w.After).Aggregate((one, other) => one!.Or(other!)), g.Key))
                    .ToList();
                if (ways.Count > MAX_WAYS)
                    return false;
            }

            if (ways.Select(w => w.After).Aggregate((one, other) => one!.Or(other!)) is not
                    { } last
                || !Forgets(ref last, from, now))
                return true;

            from = last;
        }
    }

    /// <summary>
    ///     Returns what each way through <paramref name="patch"/> on <paramref name="method"/> leaves, with
    ///     what it hands on in its state, or <see langword="null"/> when it may do something to the fight.
    /// </summary>
    private static IEnumerable<(Trace? After, object? State)>? Ways(
        MethodInfo patch,
        MethodBase method,
        Situation now,
        object? state,
        Trace? last
    )
    {
        ParameterInfo[] parameters = patch.GetParameters();
        object?[] values = parameters
            .Select(p => p.Name == "__state" ? state : now.ValueOf(p, method))
            .Select((v, i) => parameters[i].ParameterType.IsByRef ? new Variable(v) : v)
            .ToArray();
        int handsOn = Array.FindIndex(parameters, p => p.Name == "__state" && p.ParameterType.IsByRef);
        IReadOnlyList<Trace>? ways = now.At.FollowEach(patch, values, last);

        if (ways is null)
        {
            return IsHarmless(patch)
                ? [((last ?? new Trace(now.At.Steps, null, now.At.Memory)).Forget(NotesOf(patch)!), CodeTracer.Unknown)]
                : null;
        }

        return ways.All(w => w.Steps.Count == now.At.Steps.Count && LeavesFight(w, last, now))
            ? ways.Select(w => ((Trace?)w, handsOn < 0 ? state : ((Variable)values[handsOn]!).After(w)))
            : null;
    }

    /// <summary>
    ///     Returns the trace after <paramref name="patch"/> on <paramref name="method"/>, or
    ///     <see langword="null"/> when it may do something, or keep the game's own code from running.
    /// </summary>
    private static Trace? PassBy(
        MethodInfo patch,
        MethodBase method,
        Situation now,
        Dictionary<Type, object?> states,
        Trace? last
    )
    {
        ParameterInfo[] parameters = patch.GetParameters();
        Type owner = patch.DeclaringType!;
        // A number the trace doesn't know still has to come through as it was.
        bool passesOn = PassesOn(patch);
        object?[] before = new object?[parameters.Length];
        object?[] values = new object?[parameters.Length];

        for (int i = 0; i < parameters.Length; i++)
        {
            bool isByRef = parameters[i].ParameterType.IsByRef;

            if (passesOn && i == 0)
                before[i] = ModelCode.Given;
            else if (parameters[i].Name == "__state")
                before[i] = states.GetValueOrDefault(owner);
            else
            {
                object? given = now.ValueOf(parameters[i], method);
                before[i] = isByRef && given == CodeTracer.Unknown ? ModelCode.Given : given;
            }

            values[i] = isByRef ? new Variable(before[i]) : before[i];
        }

        Trace? read = now.At.Follow(patch, values, last);

        if (read is null && IsHarmless(patch))
        {
            states[owner] = CodeTracer.Unknown;
            return (last ?? new Trace(now.At.Steps, null, now.At.Memory)).Forget(NotesOf(patch)!);
        }

        if (read is not
                { } trace
            || trace.Steps.Count != now.At.Steps.Count
            || (passesOn ? trace.Result != ModelCode.Given : patch.ReturnType == typeof(bool) && trace.Result is not 1)
            || (patch.ReturnType == typeof(Exception) && trace.Result is not null)
            || parameters
                .Where(p => p.ParameterType.IsByRef && !KeepsResult(p))
                .Any(p => !Equals(((Variable)values[p.Position]!).After(trace), before[p.Position]))
            || !LeavesFight(trace, last, now))
            return null;

        if (Array.Find(parameters, p => p.Name == "__state") is
            {
                ParameterType.IsByRef: true,
            } state)
            states[owner] = ((Variable)values[state.Position]!).After(trace);

        return trace;
    }

    /// <summary>
    ///     Whether everything in the fight is as it was after <paramref name="last"/>, or before the call
    ///     when no patch ran before this one.
    /// </summary>
    private static bool LeavesFight(Trace after, Trace? last, Situation now)
    {
        ImmutableDictionary<(object Holder, object Name), object?> was = last?.Memory ?? now.At.Memory;
        return !after.Memory.Any(m => m.Key.Name is FieldInfo field
            && BelongsToFight(field)
            && !(was.TryGetValue(m.Key, out object? kept) && Equals(kept, m.Value))
        );
    }

    /// <summary>
    ///     What the code of a mod's method, and of all it may lead to in the mods, does.
    ///     <see cref="Notes"/> are those of its <paramref name="Fields"/> that it can write to. When not
    ///     all of it <paramref name="IsRead"/>, it may do anything.
    /// </summary>
    private sealed record Code(bool IsRead, bool Acts, IReadOnlySet<FieldInfo> Fields, IReadOnlySet<FieldInfo> Notes);

    /// <summary>
    ///     A patch from the mod <paramref name="Mod"/> on a method, or <see langword="null"/> for a change
    ///     to the method's own code.
    /// </summary>
    private sealed record Patch(MethodBase On, MethodInfo? Method, Module Mod);

    /// <summary>
    ///     A call to one of the game's methods, for <paramref name="Creature"/>.
    /// </summary>
    private sealed record Situation
    (
        MethodBase Called,
        IReadOnlyList<object?> Arguments,
        object? Creature,
        CardModel? Card,
        ITracePoint At,
        object? Orbs
    )
    {
        /// <summary>
        ///     Returns what Harmony would hand to <paramref name="parameter"/> of a patch on
        ///     <paramref name="method"/>, which the call leads to.
        /// </summary>
        public object? ValueOf(ParameterInfo parameter, MethodBase method)
        {
            string name = parameter.Name!;

            switch (name)
            {
                case "__instance":
                    return !Called.IsStatic && Called.DeclaringType!.IsAssignableTo(method.DeclaringType)
                        ? Arguments[0]
                        : OfType(method.DeclaringType!, name);

                case "__originalMethod":
                    return method;

                case "__exception":
                    return null;
            }

            // Harmony also gives a patch an argument by its position.
            if (name.StartsWith("__", StringComparison.Ordinal) && int.TryParse(name[2..], out int position))
                name = method.GetParameters()[position].Name!;

            // A command can take the kind of model it makes as a type.
            Type type = parameter.ParameterType;
            if (Called.IsGenericMethod && Called.GetGenericArguments()[0].IsAssignableTo(type))
                return new Stub(Called.GetGenericArguments()[0]);

            return Given(name, out object? same) ? same :
                // A command for one thing can hand it on as a list.
                name.EndsWith('s') && Given(name[..^1], out object? one) ? new[] { one } :
                Hit(type) ?? OfType(type, name);
        }

        /// <summary>
        ///     Returns the creatures that a hit on this one may be on, as the game wraps them in a list of
        ///     <paramref name="type"/>, such as one of <see cref="DamageTargetData"/>. Most patches on a hit
        ///     go by each creature alone. One that moves damage between a player and their pets may take
        ///     over the whole hit, and then treats everyone with a pet in its own way.
        /// </summary>
        private object?[]? Hit(Type type)
        {
            return type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                && Creature is Creature named
                && Arguments.Contains(named)
                && type.GetGenericArguments()[0].GetConstructor([typeof(Creature)]) is
                    { } wrapper
                    ? At
                        .LookAll(() => named.PetOwner is null && named.Pets.Count == 0
                            ? [named]
                            : named.CombatState?.PlayerCreatures ?? [named]
                        )
                        .Select(c => wrapper.Invoke([c]))
                        .ToArray()
                    : null;
        }

        private bool Given(string name, out object? value)
        {
            ParameterInfo[] given = Called.GetParameters();
            ParameterInfo? same = Array.Find(given, p => p.Name == name);
            value = same is null ? null : Arguments[(same.Position + Arguments.Count) - given.Length];
            return same is not null;
        }

        /// <summary>
        ///     Returns the only thing of <paramref name="type"/> that the call can be about.
        /// </summary>
        private object? OfType(Type type, string name)
        {
            return At.Look(Creature ?? CodeTracer.Unknown, (type, name, Card, Orbs), () => Only(type, name));
        }

        private object? Only(Type type, string name)
        {
            Creature? creature = Creature as Creature;
            return type == typeof(Creature)
                ?
                name is "target" or "creature" or "__instance" ? Creature : CodeTracer.Unknown
                : type == typeof(CardModel)
                    ? Card
                    : type == typeof(CardPlay) && Card is null
                        ? null
                        : creature is null
                            ? CodeTracer.Unknown
                            : type == typeof(MonsterModel)
                                ? creature.Monster
                                : type == typeof(Player)
                                    ? creature.Player
                                    : type == typeof(OrbQueue)
                                        ? Orbs
                                        : type == typeof(MoveState)
                                            ? creature.Monster?.NextMove
                                            : type.IsInstanceOfType(creature.CombatState)
                                                ? creature.CombatState
                                                : type.IsInstanceOfType(creature.CombatState?.RunState)
                                                    ? creature.CombatState!.RunState
                                                    : CodeTracer.Unknown;
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

using CardPlay = MegaCrit.Sts2.Core.Entities.Cards.CardPlay;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows which of the game's methods another mod has changed with Harmony, so the forecast doesn't
///     take the game's own code for all that runs. A patch that only shows something, or keeps notes
///     for its own mod, changes nothing.
/// </summary>
internal static class OtherMods
{
    /// <summary>
    ///     How many methods the search through one patch may read. Past it, the patch counts as a change.
    /// </summary>
    private const int MAX_METHODS = 2_000;

    private static readonly Assembly game = typeof(AbstractModel).Assembly;

    /// <summary>
    ///     The methods a command leads to that the forecast plays out itself, rather than reads.
    /// </summary>
    private static readonly IReadOnlyList<(string Command, IReadOnlyList<MethodBase> Behind)> inner = Inner();

    private static readonly ConcurrentDictionary<MethodBase, IReadOnlyList<Patched>> doubts = new();
    private static readonly ConcurrentDictionary<MethodInfo, bool> harmless = new();
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyList<Type>> types = new();

    /// <summary>
    ///     Whether another mod's patch on <paramref name="method"/> may change the fight.
    /// </summary>
    public static bool MayChange(MethodBase method)
    {
        return Doubts(method).Count > 0;
    }

    /// <summary>
    ///     Whether another mod's patch may change what a call to <paramref name="method"/> does. One that
    ///     finds nothing to do for these <paramref name="arguments"/> doesn't, whatever it does for
    ///     others.
    /// </summary>
    /// <param name="method">The method called.</param>
    /// <param name="arguments">
    ///     The object the method is called on, if it has one, and then its arguments.
    /// </param>
    /// <param name="card">
    ///     The card being played, or <see langword="null"/> when no card is behind the call.
    /// </param>
    /// <param name="at">Where the code makes the call.</param>
    public static bool Change(MethodBase method, IReadOnlyList<object?> arguments, CardModel? card, ITracePoint at)
    {
        return Doubts(method)
            .Any(d => d.Patch is null
                || Each(d.Method, method, arguments, card)
                    .Any(target => !PassesBy(d.Patch, d.Method, method, arguments, target, card, at))
            );
    }

    /// <summary>
    ///     Returns the patches on <paramref name="method"/>, and on what the forecast plays out behind it,
    ///     that aren't harmless whatever the fight.
    /// </summary>
    private static IReadOnlyList<Patched> Doubts(MethodBase method)
    {
        return doubts.GetOrAdd(
            method,
            static m =>
            {
                if (m.DeclaringType is null || CardVocabulary.OnlyShows(m))
                    return [];

                try
                {
                    return Behind(m).Prepend(m).Distinct().SelectMany(PatchesOn).ToList();
                }
                catch (Exception ex)
                {
                    // A patch made for another version of the game can name members this one lacks.
                    Log.Warn(
                        $"[VanillaPlusUI] Couldn't read the patches on {m.DeclaringType.Name}.{m.Name}: {ex.Message}"
                    );
                    return [new Patched(m, null)];
                }
            }
        );
    }

    private static IEnumerable<Patched> PatchesOn(MethodBase method)
    {
        MethodBase body = Instruction.BodyOf(method);
        return new[] { method, body }.Distinct().SelectMany(Read);

        static IEnumerable<Patched> Read(MethodBase target)
        {
            if (Harmony.GetPatchInfo(target) is not
                { } info)
                return [];

            IEnumerable<Patched> around = info
                .Prefixes.Concat(info.Postfixes)
                .Concat(info.Finalizers)
                .Select(p => p.PatchMethod)
                .Where(p => p.Module.Assembly != typeof(OtherMods).Assembly && !harmless.GetOrAdd(p, IsHarmless))
                .Select(p => new Patched(target, p));
            return info.Transpilers.Count > 0 && Rewrites(target) ? around.Append(new Patched(target, null)) : around;
        }
    }

    /// <summary>
    ///     Returns the methods that do the work of a command: the others of its name, which it hands its
    ///     arguments on to, and the ones the forecast knows by heart.
    /// </summary>
    private static IEnumerable<MethodBase> Behind(MethodBase method)
    {
        Type type = method.DeclaringType!;
        return type.Namespace == typeof(CreatureCmd).Namespace || type == typeof(AttackCommand)
            ? AccessTools
                .GetDeclaredMethods(type)
                .Where(m => m.Name == method.Name)
                .Concat(inner.Where(i => i.Command == method.Name).SelectMany(i => i.Behind))
            : [];
    }

    private static IReadOnlyList<(string Command, IReadOnlyList<MethodBase> Behind)> Inner()
    {
        List<MethodBase> hit =
        [
            .. AccessTools.GetDeclaredMethods(typeof(CreatureCmd)).Where(m => m.Name == nameof(CreatureCmd.Damage)),
            AccessTools.Method(typeof(Creature), nameof(Creature.DamageBlockInternal)),
            AccessTools.Method(typeof(Creature), nameof(Creature.LoseHpInternal)),
        ];
        return
        [
            (nameof(CreatureCmd.Damage), hit),
            (nameof(AttackCommand.Execute), [.. hit, AccessTools.Method(typeof(AttackCommand), "ExecuteInternal")]),
            (nameof(PowerCmd.Apply), [AccessTools.Method(typeof(PowerCmd), nameof(PowerCmd.ModifyAmount))]),
        ];
    }

    /// <summary>
    ///     Whether <paramref name="patch"/> leaves the fight alone whatever it is given. It may keep its
    ///     own notes, and it may wait for the task that a method returns.
    /// </summary>
    private static bool IsHarmless(MethodInfo patch)
    {
        ParameterInfo[] parameters = patch.GetParameters();
        return patch.ReturnType != typeof(bool)
            && parameters.All(p => !p.ParameterType.IsByRef || KeepsResult(p))
            && !(parameters.Any(p => p.Name == "__args")
                && Instruction.Read(patch).Any(i => i.Op == OpCodes.Stelem_Ref))
            && !ReachesFight(patch);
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
    ///     Whether the code of another mod's <paramref name="method"/>, or anything it may lead to in the
    ///     mods, does something to the game that isn't just for show.
    /// </summary>
    private static bool ReachesFight(MethodBase method)
    {
        return CodeSearch.Reaches(method, MAX_METHODS, ActsOnGame, Into);
    }

    private static bool ActsOnGame(MethodBase method, IReadOnlyList<Instruction> code)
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
        return isAccessor
            || code.Any(i => i.Operand switch
                {
                    FieldInfo field when i.Op == OpCodes.Stfld || i.Op == OpCodes.Stsfld => BelongsToFight(field),
                    MethodBase called when IsReflection(called) => !ReflectsOnShow(code),
                    MethodInfo called => BelongsToFight(called)
                        && !CardVocabulary.OnlyShows(called)
                        // What returns nothing is there for what it does.
                        && (called.ReturnType == typeof(void) || called.ReturnType.IsAssignableTo(typeof(Task)))
                        && !called.Name.StartsWith("add_", StringComparison.Ordinal)
                        && !called.Name.StartsWith("remove_", StringComparison.Ordinal),
                    _ => refers && i.Op.Name!.StartsWith("st", StringComparison.Ordinal) && i.Op.Name.Contains("ind"),
                }
            );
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
            .Select(i => ((FieldInfo)i.Operand!).GetValue(null))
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
    ///     Whether the patches that rewrite the code of <paramref name="method"/> do more than add calls
    ///     to harmless methods, or take out calls that only show something.
    /// </summary>
    private static bool Rewrites(MethodBase method)
    {
        List<object> before = PatchProcessor.GetOriginalInstructions(method).Select(Essence).OfType<object>().ToList();
        List<object> after = PatchProcessor.GetCurrentInstructions(method).Select(Essence).OfType<object>().ToList();
        return Without(before, after).Any(o => o is not MethodBase gone || !CardVocabulary.OnlyShows(gone))
            || Without(after, before)
                .Any(o => o is not MethodInfo added
                    || added.ReturnType != typeof(void)
                    || (!CardVocabulary.OnlyShows(added)
                        && (!KnowsGame(added.DeclaringType!.Assembly)
                            || added.GetParameters().Any(p => p.ParameterType.IsByRef)
                            || ReachesFight(added)))
                );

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
    ///     Returns the target of each call to <paramref name="method"/> that one to
    ///     <paramref name="called"/> makes, as a command for several creatures does for each of them, or a
    ///     lone <see cref="CodeTracer.Unknown"/> when it doesn't say.
    /// </summary>
    private static IReadOnlyList<object?> Each(
        MethodBase method,
        MethodBase called,
        IReadOnlyList<object?> arguments,
        CardModel? card
    )
    {
        ParameterInfo[] given = called.GetParameters();
        if (method.GetParameters().All(p => p.Name != "target")
            || Array.Find(given, p => p.Name == "targets") is not
                { } several)
            return [CodeTracer.Unknown];

        return arguments[(several.Position + arguments.Count) - given.Length] switch
        {
            CardTarget group when group == CardTarget.EveryEnemy && card is not null => card.CombatState!.Enemies
                .ToList<object?>(),
            object?[] targets => targets,
            IEnumerable<Creature> targets => targets.ToList<object?>(),
            _ => [CodeTracer.Unknown],
        };
    }

    /// <summary>
    ///     Whether <paramref name="patch"/> on <paramref name="method"/> finds nothing to do in a call to
    ///     <paramref name="called"/>, and lets the game's own code run. <paramref name="target"/> is the
    ///     creature that <paramref name="method"/> is called for, where the first call names several.
    /// </summary>
    private static bool PassesBy(
        MethodInfo patch,
        MethodBase method,
        MethodBase called,
        IReadOnlyList<object?> arguments,
        object? target,
        CardModel? card,
        ITracePoint at
    )
    {
        ParameterInfo[] own = method.GetParameters();
        ParameterInfo[] given = called.GetParameters();
        ParameterInfo[] parameters = patch.GetParameters();
        // A number the trace doesn't know still has to come through as it was.
        object?[] before = parameters
            .Select(p => ValueOf(p) is var value && p.ParameterType.IsByRef && value == CodeTracer.Unknown
                ? ModelCode.Given
                : value
            )
            .ToArray();
        object?[] values = parameters
            .Select((p, i) => p.ParameterType.IsByRef ? new Variable(before[i]) : before[i])
            .ToArray();

        return at.Follow(patch, values) is
                { } trace
            && trace.Steps.Count == at.Steps.Count
            && (patch.ReturnType != typeof(bool) || trace.Result is 1)
            && parameters
                .Where(p => p.ParameterType.IsByRef && !KeepsResult(p))
                .All(p => Equals(((Variable)values[p.Position]!).After(trace), before[p.Position]))
            && trace.Memory.All(m => m.Key.Name is not FieldInfo field
                || !BelongsToFight(field)
                || (at.Memory.TryGetValue(m.Key, out object? kept) && Equals(kept, m.Value))
            );

        object? ValueOf(ParameterInfo parameter)
        {
            string name = parameter.Name!;

            switch (name)
            {
                case "__instance" when !called.IsStatic:
                    return arguments[0];

                case "__originalMethod":
                    return method;
            }

            // Harmony also gives a patch an argument by its position.
            if (name.StartsWith("__", StringComparison.Ordinal) && int.TryParse(name[2..], out int position))
                name = own[position].Name!;

            // A command can take the kind of model it makes as a type.
            Type type = parameter.ParameterType;
            if (called.IsGenericMethod && called.GetGenericArguments()[0].IsAssignableTo(type))
                return new Stub(called.GetGenericArguments()[0]);

            if (Array.Find(given, p => p.Name == name) is
                { } same)
                return arguments[(same.Position + arguments.Count) - given.Length];

            return name == "target" ? target :
                type == typeof(CardModel) ? card :
                type == typeof(CardPlay) && card is null ? null : CodeTracer.Unknown;
        }
    }

    /// <summary>
    ///     A method and another mod's patch on it, which is <see langword="null"/> for a change to the
    ///     method's own code.
    /// </summary>
    private sealed record Patched(MethodBase Method, MethodInfo? Patch);
}

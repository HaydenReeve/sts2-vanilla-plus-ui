using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;

using HarmonyLib;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;

using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows what can fill in an <see cref="AsyncLocal{T}"/>, which a mod keeps for the length of a call
///     to tell its other patches what the call is for.
/// </summary>
internal static class CallScopes
{
    private const BindingFlags OWN
        = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>
    ///     The commands that the forecast plays out one at a time. Only what answers one of them runs
    ///     inside it.
    /// </summary>
    private static readonly HashSet<Type> commands = [typeof(CreatureCmd), typeof(PowerCmd), typeof(Creature)];

    private static readonly ConcurrentDictionary<Module, Mod> mods = new();
    private static readonly ConcurrentDictionary<FieldInfo, Filling?> fillings = new();

    /// <summary>
    ///     Returns what can fill in <paramref name="scope"/>, or <see langword="null"/> when that isn't
    ///     only patches, or when one on a command leaves the scope filled in for whoever gave the command.
    /// </summary>
    public static Filling? Of(FieldInfo scope)
    {
        return fillings.GetOrAdd(scope, Find);
    }

    /// <summary>
    ///     Returns what <see cref="Of"/> does. Nothing finds the code that fills in a scope of a generic
    ///     class, or one that another mod may reach. Code that needs a mod that isn't there can't be read.
    /// </summary>
    private static Filling? Find(FieldInfo scope)
    {
        string? home = scope.Module.Assembly.GetName().Name;
        if (scope.DeclaringType!.IsGenericType
            || GameplayMods
                .Changing.SelectMany(m => m.assemblies)
                .Any(a => a.GetReferencedAssemblies().Any(r => r.Name == home)))
            return null;

        try
        {
            return mods.GetOrAdd(scope.Module, static m => new Mod(m)).FillingOf(scope);
        }
        catch (Exception ex) when (ex is IOException or TypeLoadException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Forgets what the mods were found to do, because they may have made other patches.
    /// </summary>
    public static void Forget()
    {
        mods.Clear();
        fillings.Clear();
    }

    /// <summary>
    ///     What fills a scope in. <paramref name="InCommands"/> says that a patch on a command does, for what
    ///     happens inside it. <paramref name="Around"/> are the other methods with such a patch.
    /// </summary>
    public sealed record Filling(bool InCommands, IReadOnlyList<MethodBase> Around);

    /// <summary>
    ///     The code of one mod, for finding what leads to a place in it.
    /// </summary>
    private sealed class Mod
    {
        private readonly IReadOnlyList<(MethodBase Method, byte[] Code)> code;
        private readonly ILookup<MethodBase, MethodBase> patched;

        /// <summary>
        ///     The <c>async</c> method that each state machine belongs to.
        /// </summary>
        private readonly IReadOnlyDictionary<Type, MethodBase> starts;

        public Mod(Module module)
        {
            code = AccessTools
                .GetTypesFromAssembly(module.Assembly)
                .SelectMany(t => t.GetMethods(OWN).Concat<MethodBase>(t.GetConstructors(OWN)))
                .Select(m => (m, m.GetMethodBody()?.GetILAsByteArray() ?? []))
                .Where(m => m.Item2.Length > 0)
                .ToList();
            starts = code
                .Select(m => (m.Method, Machine: m.Method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType))
                .Where(m => m.Machine is not null)
                .ToDictionary(m => m.Machine!, m => m.Method);
            patched = Harmony
                .GetAllPatchedMethods()
                .SelectMany(on => OtherMods.PatchesOn(on).Where(p => p.Module == module).Select(p => (on, p)))
                .ToLookup(p => (MethodBase)p.p, p => p.on);
        }

        /// <inheritdoc cref="CallScopes.Of"/>
        public Filling? FillingOf(FieldInfo scope)
        {
            Queue<(MethodBase Method, bool Ends)> unread = new(
                Naming(scope).Where(m => m is not ConstructorInfo { IsStatic: true } && Fills(m, scope)).Select(m => (m, IsMachine(m)))
            );
            HashSet<(MethodBase, bool)> found = [.. unread];
            HashSet<MethodBase> around = [];
            bool inCommands = false;

            while (unread.TryDequeue(out (MethodBase Method, bool Ends) next))
            {
                if (LeadingTo(next.Method) is not
                    { } callers)
                    return null;

                foreach (MethodBase on in patched[next.Method])
                {
                    if (!commands.Contains(OuterOf(on.DeclaringType!)))
                        around.Add(on);
                    else if (next.Ends)
                        inCommands = true;
                    else
                        return null;
                }

                foreach ((MethodBase, bool) caller in callers.Select(c => (c, next.Ends || IsMachine(c))))
                {
                    if (found.Add(caller))
                        unread.Enqueue(caller);
                }
            }

            return new Filling(inCommands, around.ToList());
        }

        /// <summary>
        ///     Returns what in the mod runs <paramref name="method"/>, or <see langword="null"/> when
        ///     something else may as well.
        /// </summary>
        private IReadOnlyList<MethodBase>? LeadingTo(MethodBase method)
        {
            if (IsMachine(method))
                return starts.TryGetValue(method.DeclaringType!, out MethodBase? start) ? [start] : null;

            if (method.IsVirtual || method.IsGenericMethod || method.DeclaringType!.IsGenericType)
                return null;

            List<MethodBase> callers = Naming(method).ToList();
            return callers.Count > 0 || patched.Contains(method) ? callers : null;
        }

        /// <summary>
        ///     Returns the methods whose code names <paramref name="member"/>.
        /// </summary>
        private IEnumerable<MethodBase> Naming(MemberInfo member)
        {
            byte[] token = BitConverter.GetBytes(member.MetadataToken);
            return code.Where(m => m.Code.AsSpan().IndexOf(token) >= 0).Select(m => m.Method);
        }

        /// <summary>
        ///     Whether <paramref name="method"/> does anything with <paramref name="scope"/> but read it.
        /// </summary>
        private static bool Fills(MethodBase method, FieldInfo scope)
        {
            IReadOnlyList<Instruction> read = Instruction.Read(method);
            return read
                .Where((i, at) => i.Operand is FieldInfo field
                    && field == scope
                    && !(i.Op == OpCodes.Ldsfld && read[at + 1].Operand is MethodInfo { Name: "get_Value" })
                )
                .Any();
        }

        private static bool IsMachine(MethodBase method)
        {
            return method.DeclaringType!.IsAssignableTo(typeof(IAsyncStateMachine));
        }

        private static Type OuterOf(Type type)
        {
            return type.DeclaringType is { } outer ? OuterOf(outer) : type;
        }
    }
}

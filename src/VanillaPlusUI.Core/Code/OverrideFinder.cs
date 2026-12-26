using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Finds the types that override one of a set of methods with code that reaches a call of
///     interest. It reads the code without running it, and remembers its answer for each type.
/// </summary>
/// <remarks>
///     It follows calls into the type itself, its base classes, and, outside <see cref="home"/>, into
///     the rest of the type's own assembly. It takes a call for reached wherever it stands, so a type
///     whose effect waits for a condition counts too. Code that can't be read counts as reaching one.
/// </remarks>
public sealed class OverrideFinder
{
    /// <summary>
    ///     How many methods one type's search may read. Past it, the type counts as reaching a call.
    /// </summary>
    private const int MAX_METHODS = 200;

    private const BindingFlags INSTANCE = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Assembly home;
    private readonly Func<MethodBase, bool> isOfInterest;
    private readonly HashSet<string> overrides;
    private readonly Dictionary<Type, bool> seen = new();

    /// <summary>
    ///     Creates a finder for types that override any of the methods named in
    ///     <paramref name="overrides"/>, which <paramref name="home"/> declares.
    /// </summary>
    public OverrideFinder(Assembly home, IEnumerable<string> overrides, Func<MethodBase, bool> isOfInterest)
    {
        this.home = home;
        this.overrides = [.. overrides];
        this.isOfInterest = isOfInterest;
    }

    /// <summary>
    ///     Whether <paramref name="type"/> has such an override.
    /// </summary>
    public bool Matches(Type type)
    {
        if (!seen.TryGetValue(type, out bool matches))
            seen[type] = matches = Overrides(type).Any(m => Reaches(m, type));

        return matches;
    }

    private IEnumerable<MethodInfo> Overrides(Type type)
    {
        return type
            .GetMethods(INSTANCE)
            .Where(m => overrides.Contains(m.Name)
                && m.GetBaseDefinition() is var declared
                && declared.DeclaringType != m.DeclaringType
                && declared.DeclaringType?.Assembly == home
            );
    }

    private bool Reaches(MethodBase start, Type type)
    {
        HashSet<MethodBase> found = [start];
        Queue<MethodBase> unread = new(found);

        while (unread.TryDequeue(out MethodBase? method))
        {
            IReadOnlyList<Instruction> code;

            try
            {
                code = Instruction.Read(Instruction.BodyOf(method));
            }
            catch (Exception)
            {
                // A mod built for another version of the game can name members this one lacks.
                return true;
            }

            foreach (MethodBase called in code.Select(i => i.Operand).OfType<MethodBase>())
            {
                if (isOfInterest(called))
                    return true;

                if (IsOwnCode(called, type) && VersionIn(type, called) is var actual && found.Add(actual))
                    unread.Enqueue(actual);
            }

            if (found.Count > MAX_METHODS)
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Returns the version of <paramref name="called"/> that runs on a <paramref name="type"/>, such
    ///     as its own override of a method its base class calls.
    /// </summary>
    private static MethodBase VersionIn(Type type, MethodBase called)
    {
        if (called is not MethodInfo
            {
                IsVirtual: true,
            } method
            || method.DeclaringType?.IsAssignableFrom(type) != true)
            return called;

        MethodInfo declared = method.GetBaseDefinition();
        return type.GetMethods(INSTANCE).FirstOrDefault(m => m.GetBaseDefinition() == declared) ?? called;
    }

    private bool IsOwnCode(MethodBase method, Type type)
    {
        if (method.DeclaringType is not
            { } declarer)
            return false;

        if (declarer.Assembly != home)
            return declarer.Assembly == type.Assembly;

        // The compiler nests lambdas and state machines inside the type that holds them, or inside its base.
        for (Type? outer = declarer; outer is not null; outer = outer.DeclaringType)
        {
            if (outer.IsAssignableFrom(type))
                return true;
        }

        return false;
    }
}

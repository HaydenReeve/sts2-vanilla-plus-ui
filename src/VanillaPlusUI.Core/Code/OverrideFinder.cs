using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Finds the types that override one of a set of methods with code that reaches a call of
///     interest. It reads the code without running it, and remembers its answer for each type. Any
///     thread can ask.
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
    private readonly ConcurrentDictionary<Type, bool> seen = new();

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
        return seen.GetOrAdd(type, static (t, finder) => finder.Read(t), this);
    }

    private bool Read(Type type)
    {
        return OverridesIn(type, overrides, home)
            .Any(m => Reaches(m, type, home, code => CodeSearch.CallsIn(code).Any(isOfInterest)));
    }

    /// <summary>
    ///     Whether <paramref name="method"/> of <paramref name="type"/> leads to code that
    ///     <paramref name="isMatch"/> accepts, through the type, its base classes, and its mod.
    ///     <paramref name="home"/> is no mod.
    /// </summary>
    public static bool Reaches(
        MethodBase method,
        Type type,
        Assembly home,
        Func<IReadOnlyList<Instruction>, bool> isMatch
    )
    {
        return CodeSearch.Reaches(
            method,
            MAX_METHODS,
            (_, code) => isMatch(code),
            called => IsOwnCode(called, type, home) ? [VersionIn(type, called)] : []
        );
    }

    /// <summary>
    ///     Returns the code that <paramref name="type"/> has for any of the methods named in
    ///     <paramref name="names"/>, which <paramref name="home"/> declares.
    /// </summary>
    public static IEnumerable<MethodInfo> OverridesIn(Type type, IReadOnlyCollection<string> names, Assembly home)
    {
        return type
            .GetMethods(INSTANCE)
            .Where(m => names.Contains(m.Name)
                && m.GetBaseDefinition() is var declared
                && declared.DeclaringType != m.DeclaringType
                && declared.DeclaringType?.Assembly == home
            );
    }

    /// <summary>
    ///     Returns the version of <paramref name="called"/> that runs on a <paramref name="type"/>, such
    ///     as its own override of a method its base class calls.
    /// </summary>
    public static MethodBase VersionIn(Type type, MethodBase called)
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

    private static bool IsOwnCode(MethodBase method, Type type, Assembly home)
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

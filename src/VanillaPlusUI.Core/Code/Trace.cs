using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace VanillaPlusUI.Core.Code;

/// <summary>What a traced method does.</summary>
/// <param name="Steps">
///     The steps taken, in order, after those of any trace before it.
/// </param>
/// <param name="Result">
///     What the method returns, or <see cref="CodeTracer.Unknown"/>.
/// </param>
/// <param name="Memory">
///     What the method wrote to live objects, which the trace keeps aside, by object and field.
/// </param>
public sealed record Trace
    (ImmutableList<object> Steps, object? Result, ImmutableDictionary<(object Holder, object Name), object?> Memory)
{
    /// <summary>
    ///     A trace of nothing, for the first one to go on from.
    /// </summary>
    public static Trace Empty { get; } = new(
        [],
        null,
        ImmutableDictionary.Create<(object, object), object?>(new Places())
    );

    /// <summary>
    ///     Returns this trace as if the code had written <paramref name="value"/> to a field of
    ///     <paramref name="holder"/>.
    /// </summary>
    /// <exception cref="MissingFieldException">
    ///     The type of <paramref name="holder"/> has no such field.
    /// </exception>
    public Trace With(Stub holder, string field, object? value)
    {
        for (Type? type = holder.Type; type is not null; type = type.BaseType)
        {
            if (type.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is
                { } found)
                return this with { Memory = Memory.SetItem((holder, found), value) };
        }

        throw new MissingFieldException(holder.Type?.Name, field);
    }

    /// <summary>
    ///     Returns this trace with everything unknown that <paramref name="other"/> left in another state,
    ///     for when either may have happened.
    /// </summary>
    public Trace Or(Trace other)
    {
        IEnumerable<(object, object)> disputed = Memory
            .Keys.Concat(other.Memory.Keys)
            .Where(k => !Memory.TryGetValue(k, out object? mine)
                || !other.Memory.TryGetValue(k, out object? theirs)
                || !Equals(mine, theirs)
            );
        return this with
        {
            Result = Equals(Result, other.Result) ? Result : CodeTracer.Unknown,
            Memory = Memory.SetItems(disputed.ToList().Select(k => KeyValuePair.Create(k, (object?)Lost(k.Item2)))),
        };
    }

    /// <summary>
    ///     Returns this trace with nothing known of what <paramref name="fields"/> hold, whatever the
    ///     object.
    /// </summary>
    public Trace Forget(IEnumerable<FieldInfo> fields)
    {
        return this with { Memory = Forget(Memory, fields) };
    }

    internal static ImmutableDictionary<(object, object), object?> Forget(
        ImmutableDictionary<(object Holder, object Name), object?> memory,
        IEnumerable<FieldInfo> fields
    )
    {
        HashSet<object> lost = [.. fields];
        return memory.SetItems(
            memory
                .Keys.Where(k => lost.Contains(k.Name))
                .Concat(lost.Select(f => (Holder: (object)CodeTracer.Anything, Name: f)))
                .ToList()
                .Select(k => KeyValuePair.Create(k, (object?)Lost(k.Name)))
        );
    }

    /// <summary>
    ///     Returns what stands in a field once nobody can say what it holds. A list that nothing can
    ///     replace is still a list, whatever is in it.
    /// </summary>
    private static object Lost(object name)
    {
        return name is FieldInfo
            {
                IsInitOnly: true,
            } field
            && SystemCalls.Holds(field.FieldType)
                ? new Stub(field.FieldType)
                : CodeTracer.Unknown;
    }

    /// <summary>
    ///     Tells live objects apart by identity, because the game counts some that only look alike as
    ///     equal.
    /// </summary>
    private sealed class Places : IEqualityComparer<(object Holder, object Name)>
    {
        /// <inheritdoc/>
        public bool Equals((object Holder, object Name) x, (object Holder, object Name) y)
        {
            return (x.Holder is Stub ? x.Holder.Equals(y.Holder) : ReferenceEquals(x.Holder, y.Holder))
                && x.Name.Equals(y.Name);
        }

        /// <inheritdoc/>
        public int GetHashCode((object Holder, object Name) place)
        {
            int holder = place.Holder is Stub ? place.Holder.GetHashCode() : RuntimeHelpers.GetHashCode(place.Holder);
            return HashCode.Combine(holder, place.Name);
        }
    }
}

/// <summary>
///     An object the trace knows nothing about but its type, until the code writes to it.
/// </summary>
public record Stub(Type? Type);

/// <summary>
///     A collection that the code has taken everything out of.
/// </summary>
internal sealed record Emptied(Type Type) : Stub(Type);

/// <summary>
///     A method kept as a value, with the object it is called on.
/// </summary>
public sealed record Lambda(object? Target, MethodBase Method);

/// <summary>
///     A variable to pass to a method that takes one by reference.
/// </summary>
public sealed class Variable(object? value)
{
    internal object? Initial { get; } = value;

    /// <summary>
    ///     Returns what the variable holds after <paramref name="trace"/>.
    /// </summary>
    public object? After(Trace trace)
    {
        return trace.Memory[(this, nameof(Variable))];
    }
}

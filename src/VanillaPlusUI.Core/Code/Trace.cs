using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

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
}

/// <summary>
///     An object the trace knows nothing about but its type, until the code writes to it.
/// </summary>
public record Stub(Type? Type);

/// <summary>
///     A struct that the code has yet to put anything in.
/// </summary>
internal sealed record Blank(Type Type) : Stub(Type)
{
    /// <summary>
    ///     Returns what a variable of <paramref name="type"/> holds before the code writes to it.
    /// </summary>
    public static object? Of(Type type)
    {
        return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null ? null :
            type.IsPrimitive || type.IsEnum || type == typeof(decimal)
                ? SystemCalls.Plain(Activator.CreateInstance(type)) : new Blank(type);
    }
}

/// <summary>
///     One of several objects, where the trace doesn't know which. They all share its type when it
///     has one.
/// </summary>
public abstract record AnyOf(Type? Type) : Stub(Type)
{
    /// <summary>
    ///     Whether this may be <paramref name="other"/>.
    /// </summary>
    public abstract bool MayBe(object other);
}

/// <summary>
///     A collection that contains only such things as <paramref name="Each"/>, where the trace
///     doesn't know how many. <paramref name="Type"/> is an interface, which says nothing of how it
///     is made.
/// </summary>
public sealed record Crowd(AnyOf Each, Type Type) : Stub(Type);

/// <summary>
///     A collection that the code has taken everything out of.
/// </summary>
internal sealed record Emptied(Type Type) : Stub(Type);

/// <summary>
///     A table that the code has just filed <paramref name="Value"/> in under <paramref name="Key"/>,
///     where the trace knows nothing of what else is in it.
/// </summary>
internal sealed record Filed(Type Type, object Key, object? Value) : Stub(Type);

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

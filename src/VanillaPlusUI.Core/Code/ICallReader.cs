using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Threading;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Knows the game, for a <see cref="CodeTracer"/> that doesn't.
/// </summary>
public interface ICallReader
{
    /// <summary>
    ///     Reads one call, or returns <see langword="null"/> to have the tracer follow the method's own
    ///     code. <paramref name="arguments"/> starts with the object the method is called on, if it has
    ///     one, and holds <see cref="CodeTracer.Unknown"/> for each value the trace can't follow.
    /// </summary>
    Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at);

    /// <summary>
    ///     Whether more than the code of <paramref name="method"/> runs when it is called with these
    ///     <paramref name="arguments"/>, so that nobody can say what the call does.
    /// </summary>
    bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at);

    /// <summary>
    ///     Whether <paramref name="field"/> of <paramref name="holder"/> holds now what the code would
    ///     find in it, after the steps already taken. The holder of a static field is
    ///     <see langword="null"/>.
    /// </summary>
    bool IsCurrent(FieldInfo field, object? holder, ITracePoint at);

    /// <summary>
    ///     Whether a write to <paramref name="field"/> of a live object can be kept aside. One that only a
    ///     step may change makes the code unreadable.
    /// </summary>
    bool CanWrite(FieldInfo field);

    /// <summary>
    ///     Returns the fields that <paramref name="method"/>, which can't be read, may write to or change
    ///     what they hold, or <see langword="null"/> when it may do anything else.
    /// </summary>
    IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method);

    /// <summary>
    ///     Whether nothing around the code has filled in <paramref name="scope"/>, an
    ///     <see cref="AsyncLocal{T}"/> that keeps a value for the length of a call.
    /// </summary>
    bool IsUnset(FieldInfo scope, ITracePoint at)
    {
        return false;
    }
}

/// <summary>Where a trace is when it meets a call.</summary>
public interface ITracePoint
{
    /// <summary>
    ///     What the code has written so far. See <see cref="Trace.Memory"/>.
    /// </summary>
    ImmutableDictionary<(object Holder, object Name), object?> Memory { get; }

    /// <summary>The steps taken so far, in order.</summary>
    ImmutableList<object> Steps { get; }

    /// <summary>
    ///     Returns what <paramref name="read"/> finds in the place <paramref name="name"/> of the live
    ///     <paramref name="holder"/>. Every answer that depends on the live fight goes through here or
    ///     <see cref="LookAll"/>, so that the trace knows what it rests on.
    /// </summary>
    object? Look(object holder, object name, Func<object?> read);

    /// <summary>
    ///     Returns a copy of the live objects that <paramref name="read"/> lists.
    /// </summary>
    object?[] LookAll(Func<IEnumerable<object?>> read);

    /// <summary>
    ///     Traces another method from here, or from what <paramref name="after"/> left, as if the code had
    ///     called it, and leaves this trace as it is. It returns <see langword="null"/> when the method
    ///     can't be read.
    /// </summary>
    Trace? Follow(MethodBase method, IReadOnlyList<object?> values, Trace? after = null);

    /// <summary>
    ///     Traces another method like <see cref="Follow"/>, and returns every way through it apart.
    /// </summary>
    IReadOnlyList<Trace>? FollowEach(MethodBase method, IReadOnlyList<object?> values, Trace? after = null);
}

/// <summary>
///     A step that the reader has played out already, so what it answers from then on counts it.
/// </summary>
public abstract record PlayedStep;

/// <summary>What one call does.</summary>
/// <param name="Result">
///     What the call returns, once awaited if it is a task. Two equal values must mean the same thing.
/// </param>
/// <param name="Steps">
///     What the call does to the fight, in order, or <see langword="null"/> for nothing.
/// </param>
/// <param name="Changes">
///     Whether the result takes the place of the object the method was called on, as with a builder
///     that returns itself.
/// </param>
public sealed record Call(object? Result, IReadOnlyList<object>? Steps = null, bool Changes = false)
{
    /// <summary>
    ///     Whether the reader answers for the methods the call was given. They must do nothing otherwise,
    ///     because the call may run them.
    /// </summary>
    public bool KeepsMethods { get; init; }

    /// <summary>
    ///     What the call writes to each variable it is given by reference.
    /// </summary>
    public object? Out { get; init; } = CodeTracer.Unknown;

    /// <summary>
    ///     A call that does something nobody can read for certain.
    /// </summary>
    public static Call Unreadable { get; } = new((object?)null);

    /// <summary>
    ///     A call where the way through the code ends for now.
    /// </summary>
    public static Call Ends { get; } = new((object?)null);
}

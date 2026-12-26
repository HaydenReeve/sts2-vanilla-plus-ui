using System.Collections.Generic;
using System.Reflection;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Knows what the calls in a traced method do.
/// </summary>
public interface ICallReader
{
    /// <summary>
    ///     Reads one call, or returns <see langword="null"/> when what it does isn't known for certain.
    ///     <paramref name="arguments"/> starts with the object the method is called on, if it has one, and
    ///     holds <see cref="CodeTracer.Unknown"/> for each value the trace can't follow.
    /// </summary>
    Call? Read(MethodBase method, IReadOnlyList<object?> arguments);
}

/// <summary>What one call does.</summary>
/// <param name="Result">
///     What the call returns, once awaited if it is a task. Two equal values must mean the same thing.
/// </param>
/// <param name="Step">
///     What the call does to the fight, or <see langword="null"/> for nothing.
/// </param>
public readonly record struct Call(object? Result, object? Step = null);

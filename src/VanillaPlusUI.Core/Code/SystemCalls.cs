using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     What the calls to .NET itself do in a traced method. None of them touches the fight, unless it
///     runs code it was given.
/// </summary>
internal static class SystemCalls
{
    public static Call? Read(MethodBase method, IReadOnlyList<object?> arguments)
    {
        if (IsAwait(method))
            return new Call(method.Name == "get_IsCompleted" ? 1 : arguments[0]);

        Type? type = method.DeclaringType;
        if (type == typeof(decimal) && (method.IsConstructor || method.Name is "op_Implicit" or "op_Explicit"))
            return new Call(arguments.Count == 1 ? arguments[0] : CodeTracer.Unknown);

        if (typeof(Delegate).IsAssignableFrom(type) && !method.IsConstructor)
            return null;

        return type?.Namespace is
                { } space
            && (space == "System" || space.StartsWith("System.", StringComparison.Ordinal))
            && space != "System.Reflection"
                ? new Call(CodeTracer.Unknown)
                : null;
    }

    /// <summary>
    ///     Whether the call is part of an <c>await</c>, where the result of a task passes through.
    /// </summary>
    public static bool IsAwait(MethodBase method)
    {
        return method.Name is "GetAwaiter" or "ConfigureAwait" or "get_IsCompleted" or "GetResult"
            && (typeof(Task).IsAssignableFrom(method.DeclaringType)
                || method.DeclaringType?.Namespace == typeof(TaskAwaiter).Namespace);
    }
}

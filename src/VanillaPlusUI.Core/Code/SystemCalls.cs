using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     What the calls to .NET itself do in a traced method. None of them touches the fight, unless it
///     runs code it was given or changes one of the game's own collections.
/// </summary>
internal static class SystemCalls
{
    /// <summary>
    ///     The types whose methods depend on their arguments alone.
    /// </summary>
    private static readonly HashSet<Type> values = [typeof(decimal), typeof(int), typeof(string), typeof(Math)];

    private static readonly HashSet<string> reading =
    [
        "Contains", "ContainsKey", "ContainsValue", "Equals", "Exists", "Find", "FindAll", "FindIndex",
        "GetEnumerator", "GetHashCode", "GetValueOrDefault", "IndexOf", "ToString", "TryGetValue",
    ];

    /// <summary>
    ///     Whether <paramref name="method"/> belongs to .NET. Reflection can reach anything, so it doesn't
    ///     count.
    /// </summary>
    public static bool Owns(MethodBase method)
    {
        return method.DeclaringType?.Namespace is
                { } space
            && (space == "System" || space.StartsWith("System.", StringComparison.Ordinal))
            && space != "System.Reflection";
    }

    /// <summary>
    ///     Reads a call that <see cref="Owns"/> covers, or returns <see langword="null"/> when it may do
    ///     something to the game. Once the code has <paramref name="acted"/>, the game's own collections
    ///     no longer hold what it would find in them. <paramref name="run"/> works out what a lambda
    ///     returns.
    /// </summary>
    public static Call? Read(
        MethodBase method,
        IReadOnlyList<object?> arguments,
        bool acted,
        Func<Lambda, object?[], object?> run
    )
    {
        Type type = method.DeclaringType!;
        if (method.IsConstructor)
            arguments = arguments.TakeLast(method.GetParameters().Length).ToList();

        object? first = arguments.FirstOrDefault();
        object?[]? items = acted && first is not object?[] ? null : Items(first);

        if (type == typeof(Enumerable) && items is not null)
            return new Call(Query(method, items, arguments.Skip(1).ToArray(), run));

        // A list the code makes is its own, whatever it holds.
        if (type == typeof(Enumerable) && method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToArray))
            return new Call(new Stub(((MethodInfo)method).ReturnType));

        if (Nullable.GetUnderlyingType(type) is not null)
        {
            return new Call(
                method.Name switch
                {
                    _ when first == CodeTracer.Unknown => first,
                    "get_HasValue" => first is null ? 0 : 1,
                    ".ctor" or "get_Value" => first,
                    "GetValueOrDefault" => first ?? arguments.ElementAtOrDefault(1) ?? CodeTracer.Unknown,
                    _ => CodeTracer.Unknown,
                }
            );
        }

        if (method.Name == "HasFlag" && first is int flags && arguments[1] is int flag)
            return new Call((flags & flag) == flag ? 1 : 0);

        bool isPair = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);
        if (values.Contains(type) || isPair)
            return new Call(Run(method, arguments));

        if (method.IsStatic || method.IsConstructor)
            return new Call(CodeTracer.Unknown);

        if (method.Name == nameof(GetType) && type == typeof(object))
        {
            return new Call(
                (first is Stub stub ? stub.Type : IsKnown(first) ? first!.GetType() : null) ?? CodeTracer.Unknown
            );
        }

        // What a dictionary keeps by type is no part of the fight.
        if (method.Name is "TryGetValue" or "ContainsKey"
            && first is IDictionary kept
            && IsKnown(arguments[1])
            && (!acted || arguments[1] is Type))
            return new Call(kept.Contains(arguments[1]!) ? 1 : 0);

        // A type that hides how it implements an interface puts the interface before the name.
        string name = method.Name[(method.Name.LastIndexOf('.') + 1)..];

        if (items is not null)
        {
            switch (name)
            {
                case "GetEnumerator":
                    return new Call(new Cursor(items));

                case "get_Count" or "get_Length":
                    return new Call(items.Length);

                case "get_Item" when first is not IDictionary && arguments[1] is int at && at >= 0 && at < items.Length:
                    return new Call(items[at]);

                case "Contains" when IsKnown(arguments[1]):
                    return new Call(items.Contains(arguments[1]) ? 1 : 0);
            }
        }

        // A change to a list the method made itself matters to nobody else.
        return first is Stub
            || name.StartsWith("get_", StringComparison.Ordinal)
            || reading.Contains(name)
            || !typeof(IEnumerable).IsAssignableFrom(type)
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

    /// <summary>
    ///     Returns a value the way IL sees it, where a truth value or an enum is a number.
    /// </summary>
    public static object? Plain(object? value)
    {
        return value switch
        {
            bool truth => truth ? 1 : 0,
            Enum or char or byte or sbyte or short or ushort => Convert.ToInt32(value),
            _ => value,
        };
    }

    public static bool IsKnown(object? value)
    {
        return value != CodeTracer.Unknown && value is not Stub;
    }

    private static object?[]? Items(object? value)
    {
        return value switch
        {
            object?[] items => items,
            string or Stub or null => null,
            IEnumerable live => live.Cast<object?>().Select(Plain).ToArray(),
            _ => null,
        };
    }

    private static object? Query(
        MethodBase method,
        object?[] items,
        object?[] others,
        Func<Lambda, object?[], object?> run
    )
    {
        Lambda? lambda = others.FirstOrDefault() as Lambda;
        object?[] results = lambda is null ? [] : items.Select(i => run(lambda, [i])).ToArray();
        if (results.Contains(CodeTracer.Unknown) || (lambda is null && others.Length > 0 && !IsKnown(others[0])))
            return CodeTracer.Unknown;

        object?[] matching = lambda is null ? items : items.Where((_, i) => results[i] is 1).ToArray();

        switch (method.Name)
        {
            case nameof(Enumerable.Any):
                return matching.Length > 0 ? 1 : 0;

            case nameof(Enumerable.All):
                return matching.Length == items.Length ? 1 : 0;

            case nameof(Enumerable.Count):
                return matching.Length;

            case nameof(Enumerable.Where):
                return matching;

            case nameof(Enumerable.FirstOrDefault) or nameof(Enumerable.First) when matching.Length > 0:
                return matching[0];

            case nameof(Enumerable.LastOrDefault) or nameof(Enumerable.Last) when matching.Length > 0:
                return matching[^1];

            case nameof(Enumerable.FirstOrDefault) or nameof(Enumerable.LastOrDefault)
                when !((MethodInfo)method).ReturnType.IsValueType:
                return null;

            case nameof(Enumerable.Select):
                return results;

            case nameof(Enumerable.SelectMany) when results.All(r => Items(r) is not null):
                return results.SelectMany(r => Items(r)!).ToArray();

            case nameof(Enumerable.Sum):
                object?[] terms = lambda is null ? items : results;
                return terms.All(t => t is int) ? terms.Sum(t => (int)t!) :
                    terms.All(t => t is decimal) ? terms.Sum(t => (decimal)t!) : CodeTracer.Unknown;

            case nameof(Enumerable.OfType):
                return items.Where(method.GetGenericArguments()[0].IsInstanceOfType).ToArray();

            case nameof(Enumerable.Contains) when others.Length == 1:
                return items.Contains(others[0]) ? 1 : 0;

            case nameof(Enumerable.Except) when others.Length == 1
                && Items(others[0]) is
                    { } removed:
                return items.Except(removed).ToArray();

            case nameof(Enumerable.Concat) when Items(others[0]) is
                { } more:
                return items.Concat(more).ToArray();

            case nameof(Enumerable.ToList) or nameof(Enumerable.ToArray) or nameof(Enumerable.Cast)
                or nameof(Enumerable.AsEnumerable):
                return items;

            default:
                return CodeTracer.Unknown;
        }
    }

    /// <summary>
    ///     Runs a method that depends on its arguments alone.
    /// </summary>
    private static object? Run(MethodBase method, IReadOnlyList<object?> arguments)
    {
        if (!arguments.All(IsKnown))
            return CodeTracer.Unknown;

        ParameterInfo[] parameters = method.GetParameters();
        int self = arguments.Count - parameters.Length;
        if (parameters.Any(p => p.ParameterType.IsByRef
                || (arguments[p.Position + self] is
                        { } a
                    && !Fits(a, p.ParameterType))
            ))
            return CodeTracer.Unknown;

        object?[] typed = parameters.Select(p => Typed(arguments[p.Position + self], p.ParameterType)).ToArray();

        try
        {
            return Plain(
                method is ConstructorInfo creator
                    ? creator.Invoke(typed)
                    : method.Invoke(self == 0 ? null : arguments[0], typed)
            );
        }
        catch (Exception ex) when (ex is TargetInvocationException or ArgumentException)
        {
            return CodeTracer.Unknown;
        }

        static bool Fits(object value, Type type)
        {
            return type.IsInstanceOfType(value) || (value is int && (type.IsEnum || type.IsPrimitive));
        }

        static object? Typed(object? value, Type type)
        {
            return value is null || type.IsInstanceOfType(value) ? value :
                type.IsEnum ? Enum.ToObject(type, value) : Convert.ChangeType(value, type);
        }
    }
}

/// <summary>
///     A loop's way through a collection, as it was when the loop began. The memory holds its
///     position.
/// </summary>
internal sealed class Cursor(object?[] items)
{
    public object?[] Items { get; } = items;
}

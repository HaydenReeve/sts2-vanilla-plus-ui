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
public static class SystemCalls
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
    ///     What only says whether a table has a key.
    /// </summary>
    private static readonly HashSet<string> looking = ["TryGetValue", "ContainsKey"];

    /// <summary>What needs the items of a collection.</summary>
    private static readonly HashSet<string> listing =
    [
        "GetEnumerator", "get_Count", "get_Length", "get_Item", "Contains", "IndexOf",
    ];

    /// <summary>
    ///     What finds nothing in an empty collection, and takes nothing out of it.
    /// </summary>
    private static readonly HashSet<string> missing =
    [
        "TryGetValue", "ContainsKey", "Contains", "Remove", "TryRemove", "RemoveAll", "RemoveWhere", "Clear",
    ];

    /// <summary>
    ///     Whether <paramref name="method"/> belongs to .NET. Reflection can reach anything, so it doesn't
    ///     count. Neither does making a tuple, because its code can be followed like any other.
    /// </summary>
    public static bool Owns(MethodBase method)
    {
        return method.DeclaringType?.Namespace is
                { } space
            && (space == "System" || space.StartsWith("System.", StringComparison.Ordinal))
            && space != "System.Reflection"
            && !(method.IsConstructor && method.DeclaringType!.Name.StartsWith("ValueTuple`", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Reads a call that <see cref="Owns"/> covers, or returns <see langword="null"/> when it may do
    ///     something to the game. Once the code has <paramref name="acted"/>, the game's own collections
    ///     no longer hold what it would find in them. <paramref name="run"/> works out what a lambda
    ///     returns, and <paramref name="reads"/> notes what the call finds in the live objects.
    /// </summary>
    public static Call? Read(
        MethodBase method,
        IReadOnlyList<object?> arguments,
        bool acted,
        Func<Lambda, object?[], object?> run,
        Reads? reads = null
    )
    {
        Type type = method.DeclaringType!;
        if (method.IsConstructor)
            arguments = arguments.TakeLast(method.GetParameters().Length).ToList();

        object? first = arguments.FirstOrDefault();
        if (first is Crowd crowd && (type == typeof(Enumerable) || typeof(IEnumerable).IsAssignableFrom(type)))
            return Ask(method, crowd, arguments.Skip(1).ToArray(), run);

        // A step changes which things there are, but not a set of kinds, such as the rules that apply.
        acted = acted && first?.GetType().GetGenericArguments() is not
        [
            {
                IsEnum: true,
            },
        ];
        bool isOpen = !acted || first is object?[] or Emptied;

        if (type == typeof(Enumerable)
            && isOpen
            && Items(first, reads) is
                { } queried)
            return new Call(Query(method, queried, arguments.Skip(1).ToArray(), run, reads));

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

        if (method.Name == nameof(Type.GetTypeFromHandle))
            return new Call(first);

        bool isPair = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);
        if (values.Contains(type) || isPair || type.IsAssignableTo(typeof(Type)))
            return new Call(Run(method, arguments, reads));

        if (type == typeof(CollectionExtensions)
            && method.Name == nameof(CollectionExtensions.GetValueOrDefault)
            && arguments is [_, _, var fallback]
            && isOpen
            && IsEmpty(first, reads))
            return new Call(fallback);

        if (type == typeof(CollectionExtensions)
            && method.Name == nameof(CollectionExtensions.GetValueOrDefault)
            && IsKnown(first)
            && !acted)
            return new Call(Run(method, arguments, reads));

        if (method.IsConstructor && IsList(type) && (arguments.Count == 0 || arguments[0] is int))
            return new Call(new object?[0]);

        if (type == typeof(Array) && method.Name == nameof(Array.Empty))
            return new Call(Array.Empty<object?>());

        if (method.IsStatic || method.IsConstructor)
            return new Call(CodeTracer.Unknown);

        if (method.Name == nameof(GetType) && type == typeof(object))
        {
            return new Call(
                (first is Stub stub ? stub.Type : IsKnown(first) ? first!.GetType() : null) ?? CodeTracer.Unknown
            );
        }

        // What the code has yet to make is in none of the fight's tables.
        if (looking.Contains(method.Name)
            && IsKnown(first)
            && arguments[1] is Stub
            {
                Type: not null,
            } and not (AnyOf or Blank))
            return new Call(0);

        // What a dictionary keeps by type is no part of the fight.
        if (looking.Contains(method.Name)
            && IsKnown(first)
            && IsKnown(arguments[1])
            && (!acted || arguments[1] is Type))
        {
            object? has = Run(method, arguments.Take(2).ToList(), reads);
            return has == CodeTracer.Unknown || method.Name != "TryGetValue"
                ? new Call(has)
                : new Call(has) { Out = Found(method, first!, arguments[1], reads) };
        }

        // Nothing is in an empty collection, and nothing comes out of it.
        if (missing.Contains(method.Name) && isOpen && IsEmpty(first, reads))
            return new Call(0);

        if (method.Name == "GetOrAdd"
            && first is IDictionary table
            && arguments[1] is Type kind
            && Kept(table, kind, reads) is var kept
            && kept != CodeTracer.Unknown)
            return new Call(kept);

        // A type that hides how it implements an interface puts the interface before the name.
        string name = method.Name[(method.Name.LastIndexOf('.') + 1)..];

        if (isOpen
            && listing.Contains(name)
            && Items(first, reads) is
                { } items)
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

                case "IndexOf" when IsKnown(arguments[1]):
                    return new Call(Array.IndexOf(items, arguments[1]));
            }
        }

        // A change to a list the method made itself matters to nobody else.
        return first is Stub and not Emptied
            || name.StartsWith("get_", StringComparison.Ordinal)
            || reading.Contains(name)
            || !typeof(IEnumerable).IsAssignableFrom(type)
                ? new Call(CodeTracer.Unknown)
                : null;
    }

    /// <summary>
    ///     Reads a call to <paramref name="crowd"/>, or to what goes through it, with
    ///     <paramref name="others"/> as the rest of its arguments. It returns <see langword="null"/> for one
    ///     that puts something else in it.
    /// </summary>
    private static Call? Ask(
        MethodBase method,
        Crowd crowd,
        object?[] others,
        Func<Lambda, object?[], object?> run
    )
    {
        // It doesn't matter which of them a lambda picks, but the lambda may do something itself.
        object? result = others.FirstOrDefault() is Lambda lambda ? run(lambda, [crowd.Each]) : null;

        return method.Name[(method.Name.LastIndexOf('.') + 1)..] switch
        {
            "ctor" or "GetEnumerator" or "Where" or "OrderBy" or "OrderByDescending" or "ThenBy"
                or "ThenByDescending" or "Reverse" or "Distinct" or "Skip" or "Take" or "ToList" or "ToArray"
                or "AsEnumerable" or "AsReadOnly" or "FindAll" => new Call(crowd),
            "get_Item" or "First" or "Last" or "Single" or "ElementAt" => new Call(crowd.Each),
            "Select" when result is AnyOf each => new Call(new Crowd(each, typeof(IEnumerable))),
            "Add" or "AddRange" or "Insert" or "InsertRange" or "set_Item" or "ForEach" => null,
            _ => new Call(CodeTracer.Unknown),
        };
    }

    private static bool IsList(Type type)
    {
        return type.IsGenericType
            && (type.GetGenericTypeDefinition() == typeof(List<>) || type.GetGenericTypeDefinition() == typeof(HashSet<>));
    }

    /// <summary>
    ///     Returns a list of its own with <paramref name="items"/>, which no other list is mistaken for.
    /// </summary>
    private static object?[] Copy(IReadOnlyCollection<object?> items)
    {
        object?[] copy = new object?[items.Count];
        int at = 0;
        foreach (object? item in items)
            copy[at++] = item;

        return copy;
    }

    /// <summary>
    ///     Returns what a <paramref name="list"/> of the code's own holds once <paramref name="method"/> has
    ///     put <paramref name="added"/> in it, or <see langword="null"/> when that isn't what it does.
    ///     Nobody knows what is in one that takes an unknown thing.
    /// </summary>
    internal static object? Grown(MethodBase method, object?[] list, object? added, Reads? reads)
    {
        if (!IsList(method.DeclaringType!) || method.Name is not ("Add" or "AddRange"))
            return null;

        object?[]? more = method.Name == "Add" ? [added] : Items(added, reads);
        bool isSet = method.DeclaringType!.GetGenericTypeDefinition() == typeof(HashSet<>);
        return more?.All(IsKnown) != true ? new Stub(method.DeclaringType) :
            isSet && list.Contains(added) ? list : Copy([.. list, .. more]);
    }

    /// <summary>
    ///     Returns what <paramref name="looks"/>, which tries to get a value, writes to its variable for
    ///     the <paramref name="key"/> in the live <paramref name="table"/>.
    /// </summary>
    private static object? Found(MethodBase looks, object table, object? key, Reads? reads)
    {
        return reads is null ? Find() : reads.Note(table, (looks, key), Find);

        object? Find()
        {
            object?[] given = [Typed(key, looks.GetParameters()[0].ParameterType), null];
            looks.Invoke(table, given);
            return Plain(given[1]);
        }
    }

    /// <summary>
    ///     Returns what <paramref name="table"/> keeps for <paramref name="kind"/>, or
    ///     <see cref="CodeTracer.Unknown"/> when it has nothing yet.
    /// </summary>
    private static object? Kept(IDictionary table, Type kind, Reads? reads)
    {
        return reads is null ? Find() : reads.Note(table, kind, Find);

        object? Find()
        {
            return table.Contains(kind) ? Plain(table[kind]) : CodeTracer.Unknown;
        }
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
    ///     Whether an object of <paramref name="type"/> only holds what code puts in it, such as a list.
    /// </summary>
    public static bool Holds(Type type)
    {
        return type is
        {
            IsValueType: false,
            Namespace: "System.Collections.Generic" or "System.Collections.Concurrent"
            or "System.Runtime.CompilerServices" or "System.Threading",
        };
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

    internal static bool IsKnown(object? value)
    {
        return value != CodeTracer.Unknown && value is not Stub;
    }

    private static bool IsEmpty(object? value, Reads? reads)
    {
        return value switch
        {
            Emptied => true,
            string or not IEnumerable => false,
            IEnumerable live => reads is null
                ? !live.Cast<object?>().Any()
                : reads.Note(live, nameof(IsEmpty), () => !live.Cast<object?>().Any()) is true,
        };
    }

    private static object?[]? Items(object? value, Reads? reads)
    {
        return value switch
        {
            object?[] items => reads?.NoteAll(items, () => items) ?? items,
            Emptied => [],
            string or Stub or null => null,
            IEnumerable live => reads?.NoteAll(live, () => ItemsOf(live)) ?? ItemsOf(live).ToArray(),
            _ => null,
        };

        static IEnumerable<object?> ItemsOf(IEnumerable live)
        {
            return live.Cast<object?>().Select(Plain);
        }
    }

    private static object? Query(
        MethodBase method,
        object?[] items,
        object?[] others,
        Func<Lambda, object?[], object?> run,
        Reads? reads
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

            case nameof(Enumerable.SelectMany) when results.All(r => Items(r, reads) is not null):
                return results.SelectMany(r => Items(r, reads)!).ToArray();

            case nameof(Enumerable.Sum):
                object?[] terms = lambda is null ? items : results;
                return terms.Length == 0 ? Plain(Activator.CreateInstance(((MethodInfo)method).ReturnType)) :
                    terms.All(t => t is int) ? terms.Sum(t => (int)t!) :
                    terms.All(t => t is decimal) ? terms.Sum(t => (decimal)t!) : CodeTracer.Unknown;

            case nameof(Enumerable.OrderBy) when lambda is not null && results.All(r => r is int):
                return items.Zip(results).OrderBy(p => (int)p.Second!).Select(p => p.First).ToArray();

            case nameof(Enumerable.OfType):
                return items.Where(method.GetGenericArguments()[0].IsInstanceOfType).ToArray();

            case nameof(Enumerable.Contains) when others.Length == 1:
                return items.Contains(others[0]) ? 1 : 0;

            case nameof(Enumerable.Except) when others.Length == 1
                && Items(others[0], reads) is
                    { } removed:
                return items.Except(removed).ToArray();

            case nameof(Enumerable.Concat) when Items(others[0], reads) is
                { } more:
                return items.Concat(more).ToArray();

            case nameof(Enumerable.Skip) when others is [int passed]:
                return items.Skip(passed).ToArray();

            case nameof(Enumerable.ToList):
                return Copy(items);

            case nameof(Enumerable.ToArray) or nameof(Enumerable.Cast)
                or nameof(Enumerable.AsEnumerable):
                return items;

            default:
                return CodeTracer.Unknown;
        }
    }

    /// <summary>
    ///     Runs a method that depends on its <paramref name="arguments"/> alone, which end before any that
    ///     it only writes to.
    /// </summary>
    private static object? Run(MethodBase method, IReadOnlyList<object?> arguments, Reads? reads)
    {
        if (!arguments.All(IsKnown))
            return CodeTracer.Unknown;

        ParameterInfo[] parameters = method.GetParameters();
        int self = method.IsStatic || method.IsConstructor ? 0 : 1;
        if (parameters.Any(p => !p.IsOut
                && (p.ParameterType.IsByRef
                    || (arguments[p.Position + self] is
                            { } a
                        && !Fits(a, p.ParameterType)))
            ))
            return CodeTracer.Unknown;

        object?[] typed = parameters
            .Select(p => p.IsOut ? null : Typed(arguments[p.Position + self], p.ParameterType))
            .ToArray();

        // Plain values never change, and what a live object answers can.
        return reads is null || arguments.All(a => a is null or string or ValueType or Type)
            ? Answer()
            : reads.Note(Answer);

        object? Answer()
        {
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
        }

        static bool Fits(object value, Type type)
        {
            return type.IsInstanceOfType(value) || (value is int && (type.IsEnum || type.IsPrimitive));
        }
    }

    /// <summary>
    ///     Returns a value the way a method that takes a <paramref name="type"/> has to be given it.
    /// </summary>
    private static object? Typed(object? value, Type type)
    {
        return value is null || type.IsInstanceOfType(value) ? value :
            type.IsEnum ? Enum.ToObject(type, value) : Convert.ChangeType(value, type);
    }
}

/// <summary>
///     A loop's way through a collection, as it was when the loop began. The memory holds its
///     position.
/// </summary>
internal sealed class Cursor(object?[] items)
{
    /// <summary>
    ///     The items, in the order the loop takes them.
    /// </summary>
    public object?[] Items { get; } = items;
}

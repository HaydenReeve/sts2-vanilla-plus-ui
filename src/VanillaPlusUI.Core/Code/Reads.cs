using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Everything that a trace has read of the live objects. The same code that reads the same again
///     does the same again, so what the trace found is still right for as long as this
///     <see cref="Hold"/>.
/// </summary>
public sealed class Reads
{
    private readonly List<Reading> others = [];
    private readonly Dictionary<(object Holder, object Name), Reading> places = new(new Places());

    /// <summary>
    ///     Returns what <paramref name="read"/> finds in the place <paramref name="name"/> of
    ///     <paramref name="holder"/>, which it reads once.
    /// </summary>
    public object? Note(object holder, object name, Func<object?> read)
    {
        if (!places.TryGetValue((holder, name), out Reading known))
            places[(holder, name)] = known = Reading.Of(read);

        return known.Value();
    }

    /// <summary>
    ///     Returns what <paramref name="read"/> finds, for a read that belongs to no one place.
    /// </summary>
    public object? Note(Func<object?> read)
    {
        Reading reading = Reading.Of(read);
        others.Add(reading);
        return reading.Value();
    }

    /// <summary>
    ///     Returns a copy of the items that <paramref name="read"/> finds. The items have to stay the
    ///     same, and not the list.
    /// </summary>
    public object?[] NoteAll(Func<IEnumerable<object?>> read)
    {
        return ((Snapshot)Note(() => new Snapshot(read().ToArray()))!).Items;
    }

    /// <summary>
    ///     Returns a copy of the items in the live <paramref name="collection"/>, which
    ///     <paramref name="read"/> lists.
    /// </summary>
    public object?[] NoteAll(object collection, Func<IEnumerable<object?>> read)
    {
        return ((Snapshot)Note(collection, nameof(Snapshot), () => new Snapshot(read().ToArray()))!).Items;
    }

    /// <summary>
    ///     Whether every read would find the same now.
    /// </summary>
    public bool Hold()
    {
        return places.Values.All(r => r.IsSame()) && others.All(r => r.IsSame());
    }

    /// <summary>
    ///     Whether two values are the same to a trace. Objects that only look alike may not stay
    ///     so.
    /// </summary>
    public static bool AreSame(object? one, object? other)
    {
        return ReferenceEquals(one, other)
            || one switch
            {
                null => false,
                string or Stub or Pointer => one.Equals(other),
                Snapshot items => other is Snapshot others
                    && items.Items.Length == others.Items.Length
                    && items.Items.Zip(others.Items).All(p => AreSame(p.First, p.Second)),
                ValueType => one.GetType() == other?.GetType()
                    && (one is IConvertible or nint or nuint
                        ? one.Equals(other)
                        : one
                            .GetType()
                            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            .All(f => AreSame(f.GetValue(one), f.GetValue(other)))),
                _ => false,
            };
    }

    private readonly record struct Reading(Func<object?> Read, object? Found)
    {
        public static Reading Of(Func<object?> read)
        {
            return new Reading(read, Try(read));
        }

        public object? Value()
        {
            if (Found is Failure failure)
                failure.Error.Throw();

            return Found;
        }

        public bool IsSame()
        {
            return Try(Read) is var now && (AreSame(now, Found) || (now is Failure && Found is Failure));
        }

        private static object? Try(Func<object?> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                return new Failure(ExceptionDispatchInfo.Capture(ex));
            }
        }
    }

    /// <summary>
    ///     What a read that throws finds, as one does when the list it goes through changes meanwhile.
    /// </summary>
    private sealed record Failure(ExceptionDispatchInfo Error);

    private sealed class Snapshot(object?[] items)
    {
        public object?[] Items { get; } = items;
    }
}

/// <summary>
///     Tells live objects apart by identity, because the game counts some that only look alike as
///     equal.
/// </summary>
internal sealed class Places : IEqualityComparer<(object Holder, object Name)>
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

using System;
using System.Collections.Generic;
using System.Reflection;

using Shouldly;

using VanillaPlusUI.Core.Code;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Traces code over a live object, changes the object, and asks whether the trace still holds.
/// </summary>
public class ReadsTests
{
    /// <summary>
    ///     The game's nodes store their address as one, and its only field is an address again.
    /// </summary>
    [Fact]
    public void AnAddressIsComparedByItsValue()
    {
        Reads.AreSame((nint)5, (nint)5).ShouldBeTrue();
        Reads.AreSame((nint)5, (nint)6).ShouldBeFalse();
        Reads.AreSame((nuint)5, (nuint)5).ShouldBeTrue();
        Reads.AreSame(((nint)5, 1), ((nint)5, 1)).ShouldBeTrue();
    }

    /// <summary>
    ///     Reflection puts a pointer in a new box at each read.
    /// </summary>
    [Fact]
    public void APointerIsComparedByItsValue()
    {
        Reads.AreSame(Boxed(5), Boxed(5)).ShouldBeTrue();
        Reads.AreSame(Boxed(5), Boxed(6)).ShouldBeFalse();

        static object? Boxed(nint address)
        {
            MethodInfo box = typeof(Pointer).GetMethod(nameof(Pointer.Box))!;
            return box.Invoke(null, [address, typeof(void).MakePointerType()]);
        }
    }

    [Fact]
    public void RowsAreTheSameWhenEachValueIs()
    {
        Alike held = new();
        Reads.AreAllSame([1, "two", held], [1, "two", held]).ShouldBeTrue();
        Reads.AreAllSame([1, "two", held], [1, "two", new Alike()]).ShouldBeFalse();
        Reads.AreAllSame([1, "two"], [1, "two", held]).ShouldBeFalse();
    }

    [Fact]
    public void ATraceHoldsUntilAFieldItReadChanges()
    {
        Counter counter = new() { Count = 2 };
        Reads reads = ReadsOf(nameof(Counter.IsHigh), counter);

        counter.Items.Add("one");
        reads.Hold().ShouldBeTrue();

        counter.Count = 3;
        reads.Hold().ShouldBeFalse();
    }

    [Fact]
    public void ATraceHoldsUntilAListItWentThroughChanges()
    {
        Counter counter = new();
        Reads reads = ReadsOf(nameof(Counter.HasItems), counter);
        reads.Hold().ShouldBeTrue();

        counter.Items.Add("one");

        reads.Hold().ShouldBeFalse();
    }

    [Fact]
    public void ATraceHoldsUntilATableAnswersAnotherWay()
    {
        Counter counter = new();
        counter.Table["other"] = 1;
        Reads reads = ReadsOf(nameof(Counter.KnowsKey), counter);

        counter.Table["another"] = 1;
        reads.Hold().ShouldBeTrue();

        counter.Table["key"] = 1;
        reads.Hold().ShouldBeFalse();
    }

    [Fact]
    public void AnObjectThatOnlyLooksTheSameIsAnother()
    {
        Counter counter = new() { Like = new Alike() };
        Reads reads = ReadsOf(nameof(Counter.HasLike), counter);

        counter.Like = new Alike();

        reads.Hold().ShouldBeFalse();
    }

    [Fact]
    public void ATraceMeetsOnlyWhatIsWrittenWhereItRead()
    {
        Counter counter = new();
        Reads reads = ReadsOf(nameof(Counter.IsHigh), counter);

        reads.MeetAny(Written(counter, nameof(Counter.Count))).ShouldBeTrue();
        reads.MeetAny(Written(CodeTracer.Anything, nameof(Counter.Count))).ShouldBeTrue();
        reads.MeetAny(Written(new Counter(), nameof(Counter.Count))).ShouldBeFalse();
        reads.MeetAny(Written(counter, nameof(Counter.Like))).ShouldBeFalse();
        reads.MeetAny(Written(CodeTracer.Anything, nameof(Counter.Like))).ShouldBeFalse();

        static Trace Written(object holder, string field)
        {
            return Trace.Empty with
            {
                Memory = Trace.Empty.Memory.SetItem((holder, typeof(Counter).GetField(field)!), CodeTracer.Unknown),
            };
        }
    }

    [Fact]
    public void AReadThatFailedHoldsNoLongerThanItFails()
    {
        Counter counter = new();
        Reads reads = new();

        Should.Throw<InvalidOperationException>(() => reads.Note(Read));

        reads.Hold().ShouldBeTrue();
        counter.Count = 1;
        reads.Hold().ShouldBeFalse();

        object? Read()
        {
            return counter.Count == 0 ? throw new InvalidOperationException() : counter.Count;
        }
    }

    private static Reads ReadsOf(string method, Counter counter)
    {
        Reads reads = new();
        new CodeTracer(new HarmlessReader(), reads)
            .Trace(typeof(Counter).GetMethod(method)!, [counter])
            .ShouldNotBeNull();
        return reads;
    }

    private sealed class Counter
    {
        public int Count;
        public Alike? Like;

        public List<string> Items { get; } = [];
        public Dictionary<string, int> Table { get; } = new();

        public bool IsHigh()
        {
            return Count > 2;
        }

        public bool HasItems()
        {
            return Items.Count > 0;
        }

        public bool KnowsKey()
        {
            return Table.ContainsKey("key");
        }

        public bool HasLike()
        {
            return Like is not null;
        }
    }

    private sealed record Alike;

    /// <summary>Knows nothing about the game.</summary>
    private sealed class HarmlessReader : ICallReader
    {
        public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return null;
        }

        public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return false;
        }

        public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
        {
            return true;
        }

        public bool CanWrite(FieldInfo field)
        {
            return false;
        }

        public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
        {
            return null;
        }
    }
}

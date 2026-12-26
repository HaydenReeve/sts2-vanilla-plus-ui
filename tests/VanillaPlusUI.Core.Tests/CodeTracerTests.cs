using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Shouldly;

using VanillaPlusUI.Core.Code;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class CodeTracerTests
{
    [Fact]
    public void AStepKeepsItsArgumentsAcrossAwaits()
    {
        Assert.Equal(["Hit 6", "Hit 3"], Trace(nameof(Cards.TwoHits)));
    }

    [Fact]
    public void ALoopWithAKnownCountRepeatsItsStep()
    {
        Assert.Equal(["Hit 2", "Hit 2", "Hit 2"], Trace(nameof(Cards.ThreeHits)));
    }

    [Fact]
    public void AChoiceThatChangesNoStepDoesNotMatter()
    {
        Assert.Equal(["Hit 6"], Trace(nameof(Cards.DifferentLooks)));
    }

    [Fact]
    public void AChoiceThatChangesAStepCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.DifferentHits)));
    }

    [Fact]
    public void ALoopWithAnUnknownCountCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.HitsPerCard)));
    }

    /// <summary>
    ///     Each pass through the loop costs as much as a call, so the tracer has to see early that the
    ///     loop has no end.
    /// </summary>
    [Fact]
    public void ALoopWithAnUnknownCountIsGivenUpAfterAFewPasses()
    {
        HitReader reader = new();
        MethodInfo method = typeof(Cards).GetMethod(nameof(Cards.HitsPerCard))!;

        new CodeTracer(reader).Trace(method, [CodeTracer.Unknown]).ShouldBeNull();

        reader.Hits.ShouldBeInRange(1, 20);
    }

    /// <summary>
    ///     A patch can call the method it is on, and following it asks about that call again.
    /// </summary>
    [Fact]
    public void AReaderThatFollowsTheSameCallAgainComesToAnEnd()
    {
        MethodInfo method = typeof(Cards).GetMethod(nameof(Cards.Mystery))!;

        new CodeTracer(new LoopingReader()).Trace(method, [CodeTracer.Unknown]).ShouldBeNull();
    }

    [Fact]
    public void AnUnknownCallCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.Mystery)));
    }

    [Fact]
    public void AHelperThatDoesNothingToTheFightIsFollowed()
    {
        Assert.Equal(["Hit 6"], Trace(nameof(Cards.WithHelper)));
    }

    [Fact]
    public void ALambdaTheCodeRunsItselfIsFollowed()
    {
        Assert.Equal(["Hit 6", "Hit 3"], Trace(nameof(Cards.HitsLater)));
    }

    [Fact]
    public void ALambdaHandedToSomethingElseCannotTakeAStep()
    {
        Assert.Null(Trace(nameof(Cards.HitsAnyTime)));
    }

    [Fact]
    public void ALoopOverLiveObjectsTakesAStepForEach()
    {
        Assert.Equal(["Hit 4", "Hit 7"], Trace(nameof(Cards.HitsEach), new List<int> { 4, 7 }));
    }

    [Fact]
    public void ALoopOverAnInterfaceReadsWhatEachPairHolds()
    {
        Dictionary<string, int?> damages = new() { ["a"] = 4, ["b"] = null };
        Assert.Equal(["Hit 4", "Hit 9"], Trace(nameof(Cards.HitsEachValue), damages));
    }

    [Fact]
    public void AQueryOverLiveObjectsIsWorkedOut()
    {
        // 4 and 7 are over 3.
        Assert.Equal(["Hit 2"], Trace(nameof(Cards.HitsForLarge), new List<int> { 2, 4, 7 }));
    }

    [Fact]
    public void AChoiceOnALiveValueGoesOneWay()
    {
        Assert.Equal(["Hit 5"], Play(new Counter { Before = 2 })!.Steps);
        Assert.Empty(Play(new Counter { Before = 1 })!.Steps);
    }

    [Fact]
    public void AWriteIsKeptAsideForTheNextTrace()
    {
        Counter counter = new() { Before = 1 };

        Trace once = Play(counter)!;

        Assert.Empty(once.Steps);
        Assert.Equal(["Hit 5"], Play(counter, once)!.Steps);
        Assert.Equal(0, counter.Now);
    }

    [Fact]
    public void AWriteThatMayNotHaveHappenedLeavesAValueUnknown()
    {
        // The next play is the second or the third.
        Counter counter = new() { Before = 1 };

        Assert.Null(Play(counter, Code.Trace.Empty.Or(Play(counter)!)));
    }

    [Fact]
    public void AGuardThatThrowsDoesNotCount()
    {
        Assert.Equal(["Hit 6"], Trace(nameof(Cards.Guarded)));
    }

    [Fact]
    public void AFinallyBlockRunsAfterItsSteps()
    {
        Assert.Equal(["Hit 6", "Hit 1"], Trace(nameof(Cards.WithFinally)));
    }

    [Fact]
    public void AStructRemembersWhatTheCodeWritesToIt()
    {
        Assert.Equal(["Hit 4", "Hit 7"], Trace(nameof(Cards.HitsFromAStruct)));
    }

    [Fact]
    public void ACopyOfAStructIsAStructOfItsOwn()
    {
        Assert.Equal(["Hit 4", "Hit 7"], Trace(nameof(Cards.HitsFromTwoStructs)));
    }

    [Fact]
    public void AListEmptiedThroughReflectionIsEmpty()
    {
        Pile pile = new() { Damages = { 4, 7 } };

        Assert.Empty(Trace(nameof(Cards.HitsWhatIsLeft), pile)!);
        Assert.Equal([4, 7], pile.Damages);
    }

    /// <summary>
    ///     Nobody can see between two calls what the code keeps for the length of one.
    /// </summary>
    [Fact]
    public void WhatIsKeptForACallIsUnknownOutsideIt()
    {
        Assert.Null(Trace(nameof(Cards.HitsDuringACall)));
    }

    [Fact]
    public void CodeThatSetsAFieldOfSomethingUnknownCannotBeRead()
    {
        Assert.Null(Trace(nameof(Cards.SetsAField)));
    }

    /// <summary>
    ///     The reader says that the code which can't be read only keeps notes, and it can't know what that
    ///     code is given to run.
    /// </summary>
    [Fact]
    public void CodeThatRunsWhatItIsGivenIsNotHarmlessByItself()
    {
        Assert.Empty(Trace(nameof(Cards.RunsNothing))!);
        Assert.Null(Trace(nameof(Cards.RunsAHit)));
    }

    [Fact]
    public void TracingNeverRunsTheCode()
    {
        Trace(nameof(Cards.TwoHits));

        Assert.Equal(0, Cards.Dealt);
    }

    /// <summary>
    ///     Traces a card with <paramref name="values"/>, or with nothing known about what it is given.
    /// </summary>
    private static IEnumerable<object>? Trace(string card, params object?[] values)
    {
        MethodInfo method = typeof(Cards).GetMethod(card, BindingFlags.Static | BindingFlags.Public)!;
        if (values.Length == 0)
            values = method.GetParameters().Select(_ => CodeTracer.Unknown).ToArray();

        return new CodeTracer(new HitReader()).Trace(method, values)?.Steps;
    }

    private static Trace? Play(Counter counter, Trace? before = null)
    {
        MethodInfo played = typeof(Counter).GetMethod(nameof(Counter.Played))!;
        return new CodeTracer(new HitReader()).Trace(played, [counter], before);
    }

    /// <summary>
    ///     Follows each method again to say whether it is changed.
    /// </summary>
    private sealed class LoopingReader : ICallReader
    {
        public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return null;
        }

        public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return at.Follow(method, arguments) is null;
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

    /// <summary>Knows only the command that hits.</summary>
    private sealed class HitReader : ICallReader
    {
        public int Hits { get; private set; }

        public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            if (method.Name != nameof(Cards.Hit))
                return null;

            Hits++;
            return new Call(null, [$"Hit {arguments[0]}"]);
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
            return !field.IsStatic;
        }

        public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
        {
            return method.Name == nameof(Cards.Run) ? [] : null;
        }
    }

    /// <summary>
    ///     Cards written the way the game writes them.
    /// </summary>
    private static class Cards
    {
        private static readonly AsyncLocal<bool> calling = new();
        private static readonly int[] damages = [4, 7];

        /// <summary>
        ///     The damage dealt, which stays at zero unless some of this code runs.
        /// </summary>
        public static int Dealt { get; private set; }

        public static Task Hit(int damage)
        {
            Dealt += damage;
            return Task.CompletedTask;
        }

        public static async Task TwoHits()
        {
            await Hit(6);
            await Hit(3);
        }

        public static async Task ThreeHits()
        {
            for (int i = 0; i < 3; i++)
                await Hit(2);
        }

        public static async Task DifferentLooks(bool fancy)
        {
            string look = fancy ? "Fancy" : "Plain";
            await Hit(6);
            GC.KeepAlive(look);
        }

        public static async Task DifferentHits(bool strong)
        {
            await Hit(strong ? 9 : 6);
        }

        public static async Task HitsPerCard(int cards)
        {
            for (int i = 0; i < cards; i++)
                await Hit(1);
        }

        public static async Task Mystery()
        {
            await Hit(6);
            Unread();
        }

        public static async Task WithHelper()
        {
            GC.KeepAlive(Helper());
            await Hit(6);
        }

        public static async Task HitsLater()
        {
            Action later = () => Hit(3);
            await Hit(6);
            later();
        }

        public static async Task HitsAnyTime()
        {
            await Task.Run(() => Hit(3));
        }

        public static async Task HitsEach(List<int> damages)
        {
            foreach (int damage in damages)
                await Hit(damage);
        }

        public static async Task HitsEachValue(IReadOnlyDictionary<string, int?> damages)
        {
            foreach (KeyValuePair<string, int?> damage in damages)
                await Hit(damage.Value ?? 9);
        }

        public static async Task HitsForLarge(List<int> damages)
        {
            await Hit(damages.Count(d => d > 3));
        }

        public static async Task Guarded(object? target)
        {
            if (target is null)
                throw new InvalidOperationException();

            await Hit(6);
            GC.KeepAlive(target);
        }

        public static async Task WithFinally()
        {
            try
            {
                await Hit(6);
            }
            finally
            {
                await Hit(1);
            }
        }

        public static async Task HitsFromAStruct()
        {
            Row row = new(damages);
            while (row.Next(out int damage))
                await Hit(damage);
        }

        public static async Task HitsFromTwoStructs()
        {
            Row first = new(damages);
            first.Next(out int damage);
            await Hit(damage);

            Row second = first;
            second.Next(out _);
            first.Next(out damage);
            await Hit(damage);
        }

        public static async Task HitsWhatIsLeft(Pile pile)
        {
            foreach (FieldInfo field in Pile.Fields)
            {
                object? held = field.GetValue(pile);
                if (held?.GetType().GetGenericTypeDefinition() == typeof(List<>))
                    Pile.Clear.Invoke(held, null);
            }

            foreach (int damage in pile.Damages)
                await Hit(damage);
        }

        public static async Task HitsDuringACall()
        {
            if (calling.Value)
                await Hit(6);
        }

        public static async Task SetsAField(object pile)
        {
            Pile.Fields[0].SetValue(pile, null);
            await Hit(6);
        }

        public static async Task RunsNothing()
        {
            Run(static () => { });
            await Task.CompletedTask;
        }

        public static async Task RunsAHit()
        {
            Run(static () => Hit(3));
            await Task.CompletedTask;
        }

        public static void Run(Action work)
        {
            Unread();
            work();
        }

        private static int Helper()
        {
            return 4;
        }

        private static void Unread()
        {
            Dealt++;
        }
    }

    /// <summary>A row of numbers to go along.</summary>
    private struct Row(int[] numbers)
    {
        private readonly int[] numbers = numbers;
        private int at = -1;

        public bool Next(out int number)
        {
            at++;
            number = at < numbers.Length ? numbers[at] : 0;
            return at < numbers.Length;
        }
    }

    /// <summary>
    ///     What some code empties without naming it.
    /// </summary>
    private sealed class Pile
    {
        public static readonly MethodInfo Clear = typeof(List<int>).GetMethod(nameof(List<int>.Clear))!;
        public static readonly FieldInfo[] Fields = [typeof(Pile).GetField(nameof(Damages))!];
        public readonly List<int> Damages = [];
    }

    /// <summary>
    ///     A relic that hits for 5 on every third card.
    /// </summary>
    private sealed class Counter
    {
        public int Before { get; init; }
        public int Now { get; private set; }

        public async Task Played()
        {
            Now++;
            if ((Before + Now) % 3 == 0)
                await Cards.Hit(5);
        }
    }
}

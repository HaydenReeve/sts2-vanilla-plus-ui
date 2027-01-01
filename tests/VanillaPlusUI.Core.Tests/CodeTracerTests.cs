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

    /// <summary>
    ///     A write on one side of a choice that nobody knows must not show on the other.
    /// </summary>
    [Theory]
    [InlineData(nameof(Cards.ChangesALocal))]
    [InlineData(nameof(Cards.ChangesALocalAtOnce))]
    [InlineData(nameof(Cards.ChangesAReference))]
    [InlineData(nameof(Cards.ChangesALocalAfterACall))]
    public void AWriteOnOneSideOfAChoiceStaysThere(string card)
    {
        Trace(card).ShouldBeNull();
    }

    [Theory]
    [InlineData(nameof(Cards.GetsTheSameEitherWay))]
    [InlineData(nameof(Cards.PassesAReferenceOn))]
    public void AMethodWritesThroughAReference(string card)
    {
        Trace(card).ShouldBe(["Hit 6", "Hit 3"]);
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

    /// <summary>
    ///     A cast to a type that the object isn't of throws, so nothing after it runs.
    /// </summary>
    [Fact]
    public void ACastIsOnlyFollowedForAnObjectOfTheType()
    {
        Trace(nameof(Cards.HitsForAMemo), new Memo { Kept = 6 }).ShouldBe(["Hit 6"]);
        Trace(nameof(Cards.HitsForAMemo), new Counter()).ShouldBeNull();
        Trace(nameof(Cards.HitsForAMemo)).ShouldBe([$"Hit {CodeTracer.Unknown}"]);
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

    /// <summary>
    ///     The lambda fills in the note only while that is empty, and nobody knows when it runs.
    /// </summary>
    [Theory]
    [InlineData(6, "Hit 6")]
    [InlineData(0, null)]
    public void ALambdaHandedToSomethingElseOnlyPutsInDoubtWhatItWrites(int kept, string? first)
    {
        Trace(nameof(Cards.HitsAfterALateLook), new Memo { Kept = kept, Other = 3 })
            .ShouldBe([first ?? $"Hit {CodeTracer.Unknown}", "Hit 3"]);
    }

    /// <summary>
    ///     The search inside the lambda has no end that anyone can see until the memo it goes through is
    ///     known.
    /// </summary>
    [Fact]
    public void ALambdaThatEndsForWhatItHoldsIsFollowedToItsEnd()
    {
        Trace(nameof(Cards.HitsAfterALateSearch), new Memo { Kept = 6, Other = 3 }).ShouldBe(["Hit 6"]);
    }

    /// <summary>
    ///     The first trace passes by the search, which may write the note, and the next one looks at it.
    /// </summary>
    [Fact]
    public void ACallThatOnlyKeepsNotesIsFollowedOnceTheyAreNeeded()
    {
        CodeTracer tracer = new(new HitReader()) { Shortcuts = new Shortcuts() };
        MethodInfo method = typeof(Cards).GetMethod(nameof(Cards.HitsAfterASearch))!;
        Memo memo = new() { Kept = 6, Other = 3 };

        tracer.Trace(method, [memo])!.Steps.ShouldBe([$"Hit {CodeTracer.Unknown}"]);
        tracer.Shortcuts.CanLookCloser().ShouldBeTrue();
        tracer.Trace(method, [memo])!.Steps.ShouldBe(["Hit 6"]);
        tracer.Shortcuts.CanLookCloser().ShouldBeFalse();
    }

    /// <summary>
    ///     Measuring takes thousands of instructions each time, and all it says is how wide a label is.
    /// </summary>
    [Fact]
    public void ACallThatOnlyKeepsNotesIsFollowedPastWhatTakesLong()
    {
        CodeTracer tracer = new(new HitReader()) { Shortcuts = new Shortcuts() };
        MethodInfo method = typeof(Cards).GetMethod(nameof(Cards.HitsAfterADrawing))!;
        Memo memo = new() { Other = 600 };

        tracer.Trace(method, [memo])!.Steps.ShouldBe([$"Hit {CodeTracer.Unknown}"]);
        tracer.Shortcuts.CanLookCloser().ShouldBeTrue();
        tracer.Trace(method, [memo])!.Steps.ShouldBe(["Hit 4"]);
    }

    /// <summary>
    ///     The tidying takes what it writes from a call that keeps a note of its own. The trace only follows
    ///     that call once nothing else is left to look at.
    /// </summary>
    [Fact]
    public void WhatACallReturnsToCodeThatKeepsNotesIsWorkedOutLast()
    {
        CodeTracer tracer = new(new HitReader()) { Shortcuts = new Shortcuts() };
        MethodInfo method = typeof(Cards).GetMethod(nameof(Cards.HitsAfterTidying))!;
        Memo memo = new() { Kept = 6 };

        tracer.Trace(method, [memo])!.Steps.ShouldBe([$"Hit {CodeTracer.Unknown}"]);
        tracer.Shortcuts.CanLookCloser().ShouldBeTrue();
        tracer.Trace(method, [memo])!.Steps.ShouldBe([$"Hit {CodeTracer.Unknown}"]);
        tracer.Shortcuts.CanLookCloser().ShouldBeTrue();
        tracer.Trace(method, [memo])!.Steps.ShouldBe(["Hit 7"]);
        tracer.Shortcuts.CanLookCloser().ShouldBeFalse();
    }

    /// <summary>
    ///     Each choice only changes a note. The ways through therefore meet again after it.
    /// </summary>
    [Fact]
    public void ManyChoicesBetweenNotesComeToOneEnd()
    {
        CodeTracer tracer = new(new HitReader()) { Shortcuts = new Shortcuts() };
        MethodInfo method = typeof(Cards).GetMethod(nameof(Cards.HitsAfterManyNotes))!;

        tracer.Trace(method, [new Memo(), CodeTracer.Unknown])!.Steps.ShouldBe(["Hit 6"]);
    }

    [Fact]
    public void ATableSaysWhatItHoldsForAKey()
    {
        Trace(nameof(Cards.HitsFromATable), new Dictionary<int, int> { [1] = 4, [2] = 7 })
            .ShouldBe(["Hit 4", "Hit 7"]);
        Trace(nameof(Cards.HitsFromATable), new Dictionary<int, int> { [3] = 4 }).ShouldBe(["Hit 0", "Hit 6"]);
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
    public void AnEmptyStructHoldsNothingUntilTheCodeWritesToIt()
    {
        Assert.Equal(["Hit 0", "Hit 5"], Trace(nameof(Cards.HitsFromAnEmptyStruct)));
    }

    /// <summary>
    ///     Nobody knows how many piles there are, only whether the one that the code looks for can be there.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALoopThroughACrowdOnlyFindsWhatMayBeInIt(bool mayBe)
    {
        MethodInfo finds = typeof(Cards).GetMethod(nameof(Cards.Finds))!;

        new CodeTracer(new HitReader())
            .Trace(finds, [new Crowd(new AnyPile(mayBe), typeof(IReadOnlyList<Pile>)), new Pile()])!
            .Result.ShouldBe(mayBe ? CodeTracer.Unknown : 0);
    }

    [Fact]
    public void ACopyOfAStructIsAStructOfItsOwn()
    {
        Assert.Equal(["Hit 4", "Hit 7"], Trace(nameof(Cards.HitsFromTwoStructs)));
    }

    [Fact]
    public void AStructPutBackTogetherIsTheSameStruct()
    {
        (int, string) pair = (4, "four");

        new CodeTracer(new HitReader())
            .Trace(typeof(Cards).GetMethod(nameof(Cards.PutBackTogether))!, [pair])!
            .Result.ShouldBe(pair);
    }

    [Fact]
    public void AFieldOfNobodyKnowsWhatIsReadThroughReflection()
    {
        Trace(nameof(Cards.HitsAfterALookThroughReflection), CodeTracer.Unknown).ShouldBe(["Hit 6"]);
    }

    /// <summary>
    ///     A table gives back what the code has just filed in it, and only once. Under any other key, or
    ///     after another change, nobody can say what it holds.
    /// </summary>
    [Theory]
    [InlineData(nameof(Cards.HitsForWhatItFiled), 6)]
    [InlineData(nameof(Cards.HitsForWhatItTookTwice), null)]
    [InlineData(nameof(Cards.HitsForWhatAnotherFiled), null)]
    [InlineData(nameof(Cards.HitsForWhatItFiledAndCleared), 0)]
    [InlineData(nameof(Cards.HitsForWhatItFiledFirst), null)]
    public void ATableKeepsWhatTheCodeFiledLast(string card, int? hit)
    {
        Files files = new();

        Trace(card, files, new Memo(), new Memo()).ShouldBe([$"Hit {hit ?? CodeTracer.Unknown}"]);
        files.Amounts.ShouldBeEmpty();
    }

    [Fact]
    public void AListEmptiedThroughReflectionIsEmpty()
    {
        Pile pile = new() { Damages = { 4, 7 } };

        Assert.Empty(Trace(nameof(Cards.HitsWhatIsLeft), pile)!);
        Assert.Equal([4, 7], pile.Damages);
    }

    /// <summary>
    ///     The code picks what to give the method by how much that takes, and the other way would throw.
    /// </summary>
    [Fact]
    public void AMethodRunThroughReflectionIsFollowedWithWhatItIsGiven()
    {
        Trace(nameof(Cards.HitsThroughReflection), 2).ShouldBe(["Hit 6", "Hit 2"]);
    }

    /// <summary>
    ///     Nobody can say what is in an array once the code has put something in a place that isn't known,
    ///     or has given it to .NET. What another method of the mod puts in it is known.
    /// </summary>
    [Fact]
    public void WhatIsGivenThroughReflectionFollowsTheArray()
    {
        Trace(nameof(Cards.HitsWithAnUnknownRow)).ShouldBeNull();
        Trace(nameof(Cards.HitsWithARowTurnedRound)).ShouldBeNull();
        Trace(nameof(Cards.HitsWithARowFilledElsewhere)).ShouldBe(["Hit 7"]);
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

    /// <summary>
    ///     A delegate can run several methods in a row, and any of them may do something.
    /// </summary>
    [Fact]
    public void CodeThatTellsListenersIsOnlyHarmlessWhenTheyAllAre()
    {
        Action quiet = static () => { };
        Action hits = static () => Cards.Hit(3);

        Trace(nameof(Cards.HitsAndTells), quiet + quiet).ShouldBe(["Hit 6"]);
        Trace(nameof(Cards.HitsAndTells), quiet + hits).ShouldBeNull();
        Trace(nameof(Cards.HitsAndTells), CodeTracer.Unknown).ShouldBeNull();
    }

    [Fact]
    public void NothingIsInAnEmptyCollection()
    {
        Trace(nameof(Cards.HitsTheMarked), new HashSet<int>(), new Dictionary<int, int>(), CodeTracer.Unknown)
            .ShouldBe(["Hit 6"]);
    }

    /// <summary>
    ///     What an inner loop leaves behind would make each pass of the outer one look new.
    /// </summary>
    [Theory]
    [InlineData(nameof(Cards.LooksAtEach))]
    [InlineData(nameof(Cards.LooksAtEachAtOnce))]
    public void ALoopThatHasEndedLeavesNothingBehind(string card)
    {
        Trace(card).ShouldBe(["Hit 6"]);
    }

    /// <summary>
    ///     The reader says that the slow code only keeps notes, so the rest can still be read.
    /// </summary>
    [Fact]
    public void ACallThatTakesTooLongToFollowLeavesTimeForTheRest()
    {
        Trace(nameof(Cards.HitsAfterALongLook)).ShouldBe(["Hit 6"]);
    }

    [Fact]
    public void AListKnownOnlyByItsInterfaceCanHoldAnything()
    {
        Trace(nameof(Cards.HitsAfterACount), new Stub(typeof(IReadOnlyList<int>))).ShouldBe(["Hit 6"]);
        // It can be a list as well.
        Trace(nameof(Cards.HitsUnlessAList), new Stub(typeof(IReadOnlyList<int>))).ShouldBeNull();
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
            if (method.Name == nameof(Cards.Later))
                return new Call(CodeTracer.Unknown);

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
            return method.Name switch
            {
                nameof(Cards.Run) or nameof(Cards.LookForLong) => [],
                nameof(Memo.Measure) => [],
                nameof(Memo.Next) => [typeof(Memo).GetField(nameof(Memo.Asked))!],
                nameof(Memo.Search) or nameof(Memo.Draw) or nameof(Memo.Tidy) => Memo.Notes,
                _ => null,
            };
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

        public static async Task HitsForAMemo(object memo)
        {
            await Hit(((Memo)memo).Kept);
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

        public static async Task ChangesALocal(bool strong)
        {
            int damage = 6;
            if (strong)
                damage = 9;

            await Hit(damage);
        }

        public static Task ChangesALocalAtOnce(bool strong)
        {
            int damage = 6;
            if (strong)
                damage = 9;

            return Hit(damage);
        }

        public static async Task ChangesAReference(bool strong)
        {
            int damage = 6;
            Strengthen(strong, ref damage);
            await Hit(damage);
        }

        public static async Task ChangesALocalAfterACall(bool strong)
        {
            int damage = 6;
            if (Either(strong) == 1)
                damage = 9;

            await Hit(damage);
        }

        public static async Task GetsTheSameEitherWay(bool fancy)
        {
            Pick(fancy, out int damage);
            await Hit(damage);
            await Hit(3);
        }

        public static async Task PassesAReferenceOn(bool fancy)
        {
            int damage = 3;
            int rest = damage;
            PassOn(fancy, ref damage);
            await Hit(damage);
            await Hit(rest);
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

        public static async Task HitsAfterALateLook(Memo memo)
        {
            Later(() => memo.Look());
            await Hit(memo.Kept);
            await Hit(memo.Other);
        }

        public static async Task HitsAfterALateSearch(Memo memo)
        {
            Later(() => memo.Search());
            await Hit(memo.Kept);
        }

        public static async Task HitsAfterASearch(Memo memo)
        {
            memo.Search();
            await Hit(memo.Kept);
        }

        public static async Task HitsAfterTidying(Memo memo)
        {
            memo.Tidy();
            await Hit(memo.Kept);
        }

        public static async Task HitsAfterADrawing(Memo memo)
        {
            memo.Draw();
            await Hit(memo.Kept);
        }

        public static async Task HitsAfterManyNotes(Memo memo, bool strong)
        {
            for (int i = 0; i < 10; i++)
            {
                if (strong)
                    memo.Width = i;
            }

            await Hit(6);
        }

        public static async Task HitsFromATable(Dictionary<int, int> damages)
        {
            damages.TryGetValue(1, out int damage);
            int other = damages.GetValueOrDefault(2, 6);
            await Hit(damage);
            await Hit(other);
        }

        public static void Later(Action work)
        {
            Unread();
            work();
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

        public static (int, string) PutBackTogether((int, string) pair)
        {
            (string name, int number) = Swap(pair);
            pair.Item1 = number;
            pair.Item2 = name;
            return pair;
        }

        private static (string, int) Swap((int, string) pair)
        {
            return (pair.Item2, pair.Item1);
        }

        public static async Task HitsFromAStruct()
        {
            Row row = new(damages);
            while (row.Next(out int damage))
                await Hit(damage);
        }

        public static bool Finds(IReadOnlyList<Pile> piles, Pile known)
        {
            foreach (Pile pile in piles.Where(p => p.Damages.Count > 0).ToList())
            {
                if (pile == known)
                    return true;
            }

            return false;
        }

        public static async Task HitsFromAnEmptyStruct()
        {
            Mark mark = default;
            if (mark.IsSet || mark.Name is not null)
                await Hit(9);

            await Hit(mark.Damage);

            mark.Damage = 5;
            if (!mark.IsSet)
                await Hit(mark.Damage);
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

        public static async Task HitsForWhatItFiled(Files files, Memo card, Memo other)
        {
            files.Amounts.Add(card, 6);
            files.Amounts.Remove(card, out int amount);
            await Hit(amount);
        }

        public static async Task HitsForWhatItTookTwice(Files files, Memo card, Memo other)
        {
            files.Amounts.Add(card, 6);
            files.Amounts.Remove(card);
            files.Amounts.Remove(card, out int amount);
            await Hit(amount);
        }

        public static async Task HitsForWhatAnotherFiled(Files files, Memo card, Memo other)
        {
            files.Amounts.Add(other, 6);
            files.Amounts.Remove(card, out int amount);
            await Hit(amount);
        }

        public static async Task HitsForWhatItFiledAndCleared(Files files, Memo card, Memo other)
        {
            files.Amounts.Add(card, 6);
            files.Amounts.Clear();
            files.Amounts.Remove(card, out int amount);
            await Hit(amount);
        }

        public static async Task HitsForWhatItFiledFirst(Files files, Memo card, Memo other)
        {
            files.Amounts.Add(card, 6);
            files.Amounts.Add(other, 3);
            files.Amounts.Remove(card, out int amount);
            await Hit(amount);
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

        public static async Task HitsTheMarked(HashSet<int> marked, Dictionary<int, int> damages, int place)
        {
            if (marked.Contains(place))
                await Hit(1);

            await Hit(damages.GetValueOrDefault(place, 6));
        }

        public static async Task LooksAtEach(IEnumerable<object> creatures)
        {
            foreach (object _ in creatures)
            {
                foreach (int damage in damages.AsEnumerable())
                    GC.KeepAlive(damage);
            }

            await Hit(6);
        }

        public static Task LooksAtEachAtOnce(IEnumerable<object> creatures)
        {
            foreach (object _ in creatures)
            {
                foreach (int damage in damages.AsEnumerable())
                    GC.KeepAlive(damage);
            }

            return Hit(6);
        }

        public static async Task HitsUnlessAList(IReadOnlyList<int> creatures)
        {
            if (creatures is not List<int>)
                await Hit(6);
        }

        public static async Task HitsAfterALongLook(int creatures)
        {
            LookForLong(creatures);
            await Hit(6);
        }

        public static async Task HitsThroughReflection(int second)
        {
            await Reflected(6);
            await Reflected(second);
        }

        private static Task Reflected(int damage)
        {
            object[] given = Memo.Hits.GetParameters().Length == 1 ? [damage] : [damage, damage];
            return (Task)Memo.Hits.Invoke(null, given)!;
        }

        public static async Task HitsWithAnUnknownRow(int place)
        {
            object[] given = [6];
            given[place] = 7;
            await (Task)Memo.Hits.Invoke(null, given)!;
        }

        public static async Task HitsWithARowTurnedRound()
        {
            object[] given = [6];
            Array.Reverse(given);
            await (Task)Memo.Hits.Invoke(null, given)!;
        }

        public static async Task HitsWithARowFilledElsewhere()
        {
            object[] given = [6];
            Fill(given);
            await (Task)Memo.Hits.Invoke(null, given)!;
        }

        private static void Fill(object[] row)
        {
            row[0] = 7;
        }

        public static async Task HitsAfterALookThroughReflection(object memo)
        {
            GC.KeepAlive(Memo.Notes[0].GetValue(memo));
            await Hit(6);
        }

        public static async Task HitsAfterACount(IReadOnlyList<int> creatures)
        {
            GC.KeepAlive(creatures.Count);
            await Hit(6);
        }

        public static async Task HitsAndTells(Action listeners)
        {
            await Hit(6);
            listeners();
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

        public static void LookForLong(int creatures)
        {
            for (int i = 0; i < creatures; i++)
                GC.KeepAlive(i);
        }

        private static int Either(bool strong)
        {
            return strong ? 1 : 2;
        }

        private static void Strengthen(bool strong, ref int damage)
        {
            if (strong)
                damage = 9;
        }

        private static string Pick(bool fancy, out int damage)
        {
            damage = 6;
            return fancy ? "Fancy" : "Plain";
        }

        private static void PassOn(bool fancy, ref int damage)
        {
            GC.KeepAlive(Pick(fancy, out damage));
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
    private record struct Mark(string? Name, int Damage, bool IsSet);

    private sealed record AnyPile(bool IsAny) : AnyOf(typeof(Pile))
    {
        public override bool MayBe(object other)
        {
            return IsAny;
        }
    }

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
    ///     What some code files amounts in, one for each card.
    /// </summary>
    private sealed class Files
    {
        public readonly Dictionary<Memo, int> Amounts = new();
    }

    /// <summary>
    ///     Works something out once, and keeps it.
    /// </summary>
    private sealed class Memo
    {
        public static readonly FieldInfo[] Notes
            = typeof(Memo).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);

        public static readonly MethodInfo Hits = typeof(Cards).GetMethod(nameof(Cards.Hit))!;

        public int Asked;

        public int Kept { get; set; }
        public int Width { get; set; }
        public int Other { get; init; }

        public void Look()
        {
            if (Kept == 0)
                Kept = 4;
        }

        public void Search()
        {
            for (int i = 0; i < Other; i++)
                Look();
        }

        public void Tidy()
        {
            Kept = Next();
        }

        public int Next()
        {
            Asked++;
            return Kept + 1;
        }

        public void Draw()
        {
            for (int i = 0; i < 5; i++)
                Width += Measure();

            Look();
        }

        public int Measure()
        {
            int width = 0;
            for (int i = 0; i < Other; i++)
                width += i;

            return width;
        }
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

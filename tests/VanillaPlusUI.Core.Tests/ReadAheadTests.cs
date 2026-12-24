using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

using Shouldly;

using VanillaPlusUI.Core.Code;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class ReadAheadTests
{
    private static readonly TimeSpan longEnough = TimeSpan.FromSeconds(10);

    [Fact]
    public void EachThingIsReadOnce()
    {
        ConcurrentBag<string> read = [];
        ReadAhead<string> ahead = new(read.Add);

        WaitFor(ahead, "Strike", "Bash", "Strike");
        WaitFor(ahead, "Bash", "Weak");

        read.ShouldBe(["Strike", "Bash", "Weak"], true);
    }

    [Fact]
    public void WhatIsForgottenIsReadAgain()
    {
        ConcurrentBag<string> read = [];
        ReadAhead<string> ahead = new(read.Add);

        WaitFor(ahead, "Strike");
        ahead.Forget();
        WaitFor(ahead, "Strike");

        read.ShouldBe(["Strike", "Strike"]);
    }

    /// <summary>
    ///     A frame asks, so the answer has to come while the read is still going on.
    /// </summary>
    [Fact]
    public void AskingNeverWaitsForTheRead()
    {
        TaskCompletionSource gate = new();
        ReadAhead<string> ahead = new(_ => gate.Task.Wait(longEnough));

        ahead.Has(["Strike"]).ShouldBeFalse();
        ahead.Has(["Strike"]).ShouldBeFalse();

        gate.SetResult();
        WaitFor(ahead, "Strike");
    }

    [Fact]
    public void NothingIsReadOnTheThreadThatAsks()
    {
        int reader = 0;
        ReadAhead<string> ahead = new(_ => reader = Environment.CurrentManagedThreadId);

        WaitFor(ahead, "Strike");

        reader.ShouldNotBe(0);
        reader.ShouldNotBe(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void AThingThatCannotBeReadHoldsUpNothing()
    {
        ConcurrentBag<string> read = [];
        ReadAhead<string> ahead = new(t =>
            {
                if (t == "Broken")
                    throw new InvalidOperationException(t);

                read.Add(t);
            }
        );

        WaitFor(ahead, "Broken", "Strike");

        read.ShouldBe(["Strike"]);
    }

    [Fact]
    public void AskingForWhatHasBeenReadAllocatesNothing()
    {
        string[] things = ["Strike", "Bash"];
        ReadAhead<string> ahead = new(_ => { });
        WaitFor(ahead, things);
        ahead.Has(things);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ahead.Has(things);

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
    }

    private static void WaitFor(ReadAhead<string> ahead, params string[] things)
    {
        SpinWait.SpinUntil(() => ahead.Has(things), longEnough).ShouldBeTrue();
    }
}

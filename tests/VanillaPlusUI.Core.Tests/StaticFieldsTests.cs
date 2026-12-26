using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Shouldly;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Frames;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Reads the static field of a class that nothing has used yet, on a background thread.
/// </summary>
public class StaticFieldsTests
{
    private static readonly TimeSpan longEnough = TimeSpan.FromSeconds(30);

    private static int builder;

    [Fact]
    public void AClassIsSetUpOnTheThreadThatOffersTo()
    {
        object? found = null;
        Task work = Task.Run(() => StaticFields.InBackground(() =>
                found = StaticFields.Read(typeof(Fresh).GetField(nameof(Fresh.Value))!)
            )
        );

        SpinWait
            .SpinUntil(
                () =>
                {
                    StaticFields.SetUp();
                    return work.IsCompleted;
                },
                longEnough
            )
            .ShouldBeTrue();

        found.ShouldBe("ready");
        builder.ShouldBe(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void AClassThatCannotBeSetUpFailsWhereItIsRead()
    {
        Task work = Task.Run(() =>
            StaticFields.InBackground(() => StaticFields.Read(typeof(Broken).GetField(nameof(Broken.Value))!))
        );

        SpinWait
            .SpinUntil(
                () =>
                {
                    StaticFields.SetUp();
                    return work.IsCompleted;
                },
                longEnough
            )
            .ShouldBeTrue();

        work.IsFaulted.ShouldBeTrue();
    }

    private static class Fresh
    {
        public static readonly string Value;

        static Fresh()
        {
            builder = Environment.CurrentManagedThreadId;
            Value = "ready";
        }
    }

    private static class Broken
    {
        public static readonly string Value = Throw();

        static Broken() { }

        private static string Throw()
        {
            throw new InvalidOperationException();
        }
    }

#if DEBUG || UAT
    /// <summary>
    ///     Work counts from its start, and no longer once it has thrown.
    /// </summary>
    [Fact]
    public void BackgroundWorkCountsWhileItRunsAndStopsWhenItThrows()
    {
        long start = BackgroundTime.Total;
        long during = 0;

        Should.Throw<InvalidOperationException>(() => StaticFields.InBackground(() =>
                {
                    Thread.Sleep(20);
                    during = BackgroundTime.Total;
                    throw new InvalidOperationException();
                }
            )
        );

        (during - start).ShouldBeGreaterThanOrEqualTo((15 * Stopwatch.Frequency) / 1000);
        long after = BackgroundTime.Total;
        after.ShouldBeGreaterThanOrEqualTo(during);
        Thread.Sleep(5);
        BackgroundTime.Total.ShouldBe(after);
    }

    /// <summary>
    ///     The count stands still while the work waits for a class to be set up.
    /// </summary>
    [Fact]
    public async Task AWaitForTheMainThreadIsNotWork()
    {
        TaskCompletionSource started = new();
        Task work = Task.Run(() => StaticFields.InBackground(() =>
                {
                    started.SetResult();
                    StaticFields.Read(typeof(Waited).GetField(nameof(Waited.Value))!);
                }
            )
        );
        await started.Task.WaitAsync(longEnough);

        SpinWait
            .SpinUntil(
                () =>
                {
                    long at = BackgroundTime.Total;
                    Thread.Sleep(20);
                    return BackgroundTime.Total == at && !work.IsCompleted;
                },
                longEnough
            )
            .ShouldBeTrue("a wait for the main thread isn't work");

        StaticFields.SetUp();
        await work.WaitAsync(longEnough);
        long after = BackgroundTime.Total;
        Thread.Sleep(5);
        BackgroundTime.Total.ShouldBe(after);
    }

    private static class Waited
    {
        public static readonly string Value = "ready";

        static Waited() { }
    }
#endif
}

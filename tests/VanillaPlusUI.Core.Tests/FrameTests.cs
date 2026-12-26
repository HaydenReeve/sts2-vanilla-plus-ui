using System;
using System.Diagnostics;

using Shouldly;

using VanillaPlusUI.Core.Frames;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class FrameTests
{
    private static readonly long millisecond = Stopwatch.Frequency / 1000;

    private readonly FrameMeter meter = new(0);
    private long now;

    [Fact]
    public void PercentilesAreWithinOnePercentAndTheRestIsExact()
    {
        Durations durations = new();
        for (int ticks = 1; ticks <= 100_000; ticks++)
            durations.Add(ticks);

        ((double)durations.Percentile(0.5)).ShouldBe(50_000d, 500d);
        ((double)durations.Percentile(0.99)).ShouldBe(99_000d, 990d);
        durations.Mean.ShouldBe(50_000.5d);
        durations.Worst.ShouldBe(100_000);
    }

    [Fact]
    public void ShortLongAndNoDurationsAreCounted()
    {
        Durations durations = new();
        durations.Percentile(0.99).ShouldBe(0);

        durations.Add(0);
        durations.Percentile(0.99).ShouldBe(0);

        durations.Add(long.MaxValue / 2);
        durations.Worst.ShouldBe(long.MaxValue / 2);
    }

    [Fact]
    public void AFightAndASwitchEachCloseTheirOwnBucket()
    {
        Frames(50, true, false);
        FrameBucket other = End(true, true).ShouldNotBeNull();
        Frames(100, true, true);
        FrameBucket on = End(false, true).ShouldNotBeNull();
        Frames(100, false, true);
        FrameBucket off = End(false, false).ShouldNotBeNull();

        (other.IsOn, other.InFight).ShouldBe((true, false));
        (on.IsOn, on.InFight).ShouldBe((true, true));
        (off.IsOn, off.InFight).ShouldBe((false, true));
        // The frame of the change belongs to the bucket it closes, and the rest of the few to the next.
        on.Frames.ShouldBe(100 - (FrameMeter.UNSETTLED - 1));
        off.Frames.ShouldBe(on.Frames);
    }

    [Fact]
    public void OnlyAFightIsLoggedEachMinute()
    {
        End(true, false);
        now += 120 * Stopwatch.Frequency;
        End(true, false).ShouldBeNull();

        End(true, true).ShouldNotBeNull();
        now += 60 * Stopwatch.Frequency;
        End(true, true).ShouldNotBeNull();
        End(true, true).ShouldBeNull();
    }

    [Fact]
    public void UnsteadyFramesAndTheNextFewAreLeftOut()
    {
        Frames(50, true, true);
        now += 500 * millisecond;
        meter.End(now, default(ModWork), true, true, false).ShouldBeNull();
        Frames(FrameMeter.UNSETTLED, true, true);

        string line = End(true, false).ShouldNotBeNull().Describe("window");

        line.ShouldContain("frame_worst_ms=8.00");
    }

    [Fact]
    public void TheLineHoldsEveryFigure()
    {
        FrameBucket bucket = new(true, true);
        bucket.Add(8 * millisecond, new ModWork(millisecond / 10, 100, "Tick", millisecond / 10), 0, 0, TimeSpan.FromMilliseconds(1));
        bucket.Skip();
        FrameBucket spike = new(true, true);
        spike.Add(20 * millisecond, new ModWork(3 * millisecond, 500, "OnSetUp", 2 * millisecond), 2, 1, TimeSpan.FromMilliseconds(4));
        bucket.Add(spike);

        bucket
            .Describe("total")
            .ShouldMatch(
                // A percentile is near the true one, by how much depends on the stopwatch.
                @"^\[VanillaPlusUI\] Frames span=total mod=on in=fight frames=2 skipped=1 "
                + @"frame_p50_ms=[78]\.\d\d frame_p95_ms=(19|20)\.\d\d frame_p99_ms=(19|20)\.\d\d frame_worst_ms=20\.00 "
                + @"mod_mean_ms=1\.5500 mod_p99_ms=[23]\.\d{4} mod_worst_ms=3\.0000 mod_over_1ms=1 "
                + @"bytes_per_frame=300\.0 gc=2 gc_full=1 gc_pause_ms=5\.00 gc_pause_worst_ms=4\.00 worst_entry=OnSetUp worst_entry_ms=2\.0000$"
            );
    }

#if DEBUG || UAT
    // A release build leaves out every call that counts work.
    [Fact]
    public void NestedWorkCountsOnceAndUncountedWorkNotAtAll()
    {
        Failsafe failsafe = new(() => { }, action => action(), _ => { });
        byte[]? kept = null;

        ModTime.Start();
        failsafe.Run(Inner);
        ModWork work = ModTime.Take();
        failsafe.Attempt(() => kept = new byte[10_000], null);
        ModWork uncounted = ModTime.Take();

        kept.ShouldNotBeNull();
        work.Longest.ShouldBe(nameof(NestedWorkCountsOnceAndUncountedWorkNotAtAll));
        work.LongestTicks.ShouldBe(work.Ticks);
        work.Bytes.ShouldBeInRange(10_000, 11_000);
        uncounted.ShouldBe(default(ModWork));
        return;

        void Inner()
        {
            ModTime.Enter(nameof(Inner));
            kept = new byte[10_000];
            ModTime.Exit();
        }
    }
#endif

    [Fact]
    public void AFrameAllocatesNothing()
    {
        ModTime.Start();
        Frames(50, true, true);

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 100; i++)
        {
            ModTime.Enter("Tick");
            ModTime.Exit();
            now += millisecond;
            meter.End(now, ModTime.Take(), true, true, true);
        }

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
    }

    private void Frames(int count, bool isOn, bool inFight)
    {
        for (int i = 0; i < count; i++)
            End(isOn, inFight);
    }

    private FrameBucket? End(bool isOn, bool inFight)
    {
        now += 8 * millisecond;
        return meter.End(now, default(ModWork), isOn, inFight, true);
    }
}

#if DEBUG || UAT

using System;
using System.Diagnostics;

using Shouldly;

using VanillaPlusUI.Core.Frames;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Picks out long frames, and writes what is known of each as one line.
/// </summary>
public class LongFrameTests
{
    private static readonly long millisecond = Stopwatch.Frequency / 1000;

    private readonly LongFrameMeter meter = new(0);
    private long now;

    /// <summary>The limit counts as long.</summary>
    [Fact]
    public void AFrameIsLongFromFortyMilliseconds()
    {
        End(8);

        End(39).ShouldBeNull();
        End(40).ShouldNotBeNull().Length.ShouldBe(40 * millisecond);
    }

    /// <summary>
    ///     A fade or another window at either end says nothing about the game.
    /// </summary>
    [Fact]
    public void AFrameThatStartsOrEndsUnsteadyIsLeftOut()
    {
        End(500).ShouldBeNull("nothing says how the first frame started");
        End(500).ShouldNotBeNull();
        End(500, steady: false).ShouldBeNull();
        End(500).ShouldBeNull();
        End(500).ShouldNotBeNull();
    }

    /// <summary>
    ///     Each count is compared with the frame before, not with the first.
    /// </summary>
    [Fact]
    public void TheChangeIsSinceTheFrameBefore()
    {
        End(8, new FrameReading(Ms(100), Ms(10), 70, 5, 1, 300, 900));
        End(8, new FrameReading(Ms(110), Ms(12), 80, 6, 1, 310, 950));

        End(50, new FrameReading(Ms(150), Ms(15), 95, 9, 3, 305, 1000))
            .ShouldNotBeNull()
            .Change.ShouldBe(new FrameReading(Ms(40), Ms(3), 15, 3, 2, -5, 50));
    }

    /// <summary>
    ///     The limit starts again with each minute.
    /// </summary>
    [Fact]
    public void AMinuteHasTwentyLinesAndThenTheNumberLeftOut()
    {
        End(8);
        int lines = 0;

        for (int i = 0; i < 25; i++)
        {
            if (End(100) is not null)
                lines++;
        }

        lines.ShouldBe(20);
        meter.TakeLeftOut(now).ShouldBe(0, "the minute isn't over");

        now += 60 * Stopwatch.Frequency;
        meter.TakeLeftOut(now).ShouldBe(5);
        meter.TakeLeftOut(now).ShouldBe(0);
        End(100).ShouldNotBeNull();
        LongFrameMeter.DescribeLeftOut(5).ShouldBe("[VanillaPlusUI] Long frames left_out=5");
    }

    /// <summary>No line says that none were left out.</summary>
    [Fact]
    public void AMinuteWithinTheLimitLeavesNothingOut()
    {
        End(8);
        End(100).ShouldNotBeNull();

        now += 60 * Stopwatch.Frequency;

        meter.TakeLeftOut(now).ShouldBe(0);
    }

    /// <summary>Each value has its own key.</summary>
    [Fact]
    public void TheLineHoldsEveryValue()
    {
        DateTime endedAt = new DateTime(2026, 12, 25, 21, 14, 3, 512, DateTimeKind.Local).ToUniversalTime();
        FrameReading change = new(Ms(640.625), Ms(28.5), 3 * millisecond, 12, 0, 40, -7);
        ModWork work = new(12 * millisecond, 0, "Tick", 9 * millisecond);
        LongFrame frame = new(endedAt, 672 * millisecond, change, work, true, true)
        {
            Round = 2,
            Side = "Player",
            Card = "CARD.BASH",
            Action = "PlayCardAction",
            Cost = millisecond / 100d,
        };

        frame
            .Describe()
            .ShouldBe(
                "[VanillaPlusUI] Long frame at=21:14:03.512 length_ms=672.00 in=fight mod=on mod_ms=12.0000 "
                + "worst_entry=Tick worst_entry_ms=9.0000 gc_pause_ms=28.50 cpu_ms=640.63 background_ms=3.00 "
                + "pipelines_canvas=12 pipelines_other=0 resources=+40 nodes=-7 "
                + "round=2 side=Player card=CARD.BASH action=PlayCardAction log_mean_ms=0.0100"
            );
    }

    /// <summary>
    ///     A value that nobody knows reads as none.
    /// </summary>
    [Fact]
    public void WhatIsNotKnownSaysSo()
    {
        new LongFrame(DateTime.UtcNow, 40 * millisecond, default(FrameReading), default(ModWork), false, false)
            .Describe()
            .ShouldEndWith(
                "in=other mod=off mod_ms=0.0000 worst_entry=none worst_entry_ms=0.0000 gc_pause_ms=0.00 cpu_ms=0.00 "
                + "background_ms=0.00 pipelines_canvas=0 pipelines_other=0 resources=0 nodes=0 "
                + "round=none side=none card=none action=none log_mean_ms=0.0000"
            );
    }

    /// <summary>
    ///     Everything a short frame runs, apart from the engine's monitors.
    /// </summary>
    [Fact]
    public void ANormalFrameAllocatesNothing()
    {
        // The first frame sets up what the readings use.
        Frame();
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 100; i++)
            Frame();

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
        return;

        void Frame()
        {
            meter.TakeLeftOut(now);
            End(
                8,
                new FrameReading(
                    Environment.CpuUsage.TotalTime,
                    GC.GetTotalPauseDuration(),
                    BackgroundTime.Total,
                    0,
                    0,
                    0,
                    0
                )
            );
        }
    }

    private static TimeSpan Ms(double milliseconds)
    {
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private (long Length, FrameReading Change)? End(int length, FrameReading reading = default, bool steady = true)
    {
        now += length * millisecond;
        return meter.End(now, reading, steady);
    }
}
#endif

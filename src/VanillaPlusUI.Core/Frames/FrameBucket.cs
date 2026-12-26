using System;
using System.Diagnostics;
using System.Globalization;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     The frames of one kind: with the mod on or off, and in a fight or out of one.
/// </summary>
/// <param name="isOn">Whether the mod was on.</param>
/// <param name="inFight">Whether a fight was in progress.</param>
public sealed class FrameBucket(bool isOn, bool inFight)
{
    private static readonly long millisecond = Stopwatch.Frequency / 1000;

    private readonly Durations lengths = new();
    private readonly Durations modTimes = new();

    private long bytes;
    private int collections;
    private int fullCollections;
    private TimeSpan longestPause;
    private int overMillisecond;
    private TimeSpan paused;
    private int skipped;
    private ModWork worst;

    /// <summary>Whether the mod was on.</summary>
    public bool IsOn => isOn;

    /// <summary>Whether a fight was in progress.</summary>
    public bool InFight => inFight;

    /// <summary>How many frames it measured.</summary>
    public int Frames { get; private set; }

    /// <summary>
    ///     Adds a frame of <paramref name="length"/> ticks, in which the mod did <paramref name="work"/>
    ///     and the runtime made <paramref name="newCollections"/> garbage collections, of which
    ///     <paramref name="newFullCollections"/> were full. They stopped every thread for
    ///     <paramref name="newPause"/>.
    /// </summary>
    public void Add(long length, ModWork work, int newCollections, int newFullCollections, TimeSpan newPause)
    {
        Frames++;
        lengths.Add(length);
        modTimes.Add(work.Ticks);
        bytes += work.Bytes;
        collections += newCollections;
        fullCollections += newFullCollections;
        paused += newPause;
        if (newPause > longestPause)
            longestPause = newPause;

        if (work.Ticks > millisecond)
            overMillisecond++;

        if (work.Ticks > worst.Ticks)
            worst = work;
    }

    /// <summary>
    ///     Adds every frame of <paramref name="other"/>.
    /// </summary>
    public void Add(FrameBucket other)
    {
        Frames += other.Frames;
        lengths.Add(other.lengths);
        modTimes.Add(other.modTimes);
        bytes += other.bytes;
        collections += other.collections;
        fullCollections += other.fullCollections;
        paused += other.paused;
        if (other.longestPause > longestPause)
            longestPause = other.longestPause;

        overMillisecond += other.overMillisecond;
        skipped += other.skipped;
        if (other.worst.Ticks > worst.Ticks)
            worst = other.worst;
    }

    /// <summary>
    ///     Counts a frame that it leaves out of every other figure.
    /// </summary>
    public void Skip()
    {
        skipped++;
    }

    /// <summary>
    ///     Returns the figures as one line of <c>key=value</c> pairs, where <paramref name="span"/> says
    ///     what the line covers.
    /// </summary>
    public string Describe(string span)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"[VanillaPlusUI] Frames span={span} mod={(isOn ? "on" : "off")} in={(inFight ? "fight" : "other")} "
            + $"frames={Frames} skipped={skipped} "
            + $"frame_p50_ms={Ms(lengths.Percentile(0.5)):0.00} frame_p95_ms={Ms(lengths.Percentile(0.95)):0.00} "
            + $"frame_p99_ms={Ms(lengths.Percentile(0.99)):0.00} frame_worst_ms={Ms(lengths.Worst):0.00} "
            + $"mod_mean_ms={Ms(modTimes.Mean):0.0000} mod_p99_ms={Ms(modTimes.Percentile(0.99)):0.0000} "
            + $"mod_worst_ms={Ms(modTimes.Worst):0.0000} mod_over_1ms={overMillisecond} "
            + $"bytes_per_frame={(double)bytes / Math.Max(1, Frames):0.0} gc={collections} gc_full={fullCollections} "
            + $"gc_pause_ms={paused.TotalMilliseconds:0.00} gc_pause_worst_ms={longestPause.TotalMilliseconds:0.00} "
            + $"worst_entry={worst.Longest ?? "none"} worst_entry_ms={Ms(worst.LongestTicks):0.0000}"
        );
    }

    private static double Ms(double ticks)
    {
        return (ticks * 1000d) / Stopwatch.Frequency;
    }
}

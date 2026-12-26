#if DEBUG || UAT
using System;
using System.Diagnostics;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Debug and play-test builds only: picks out the frames that are long enough to feel, up to a
///     limit for each minute.
/// </summary>
/// <param name="now">
///     The stopwatch's timestamp as the first frame starts.
/// </param>
public sealed class LongFrameMeter(long now)
{
    /// <summary>
    ///     How many long frames get a line in one minute.
    /// </summary>
    internal const int MOST = 20;

    private static readonly long least = (40 * Stopwatch.Frequency) / 1000;
    private static readonly long minute = 60 * Stopwatch.Frequency;

    private FrameReading before;

    /// <summary>
    ///     How many long frames came since <see cref="opened"/>.
    /// </summary>
    private int count;

    private long last = now;

    /// <summary>
    ///     When the minute's first long frame ended.
    /// </summary>
    private long opened;

    private bool wasSteady;

    /// <summary>
    ///     Ends a frame at the timestamp <paramref name="end"/>, and returns its length in ticks and what
    ///     moved in it when it gets a line. A frame counts only when it was <paramref name="steady"/> at
    ///     its start and its end.
    /// </summary>
    public (long Length, FrameReading Change)? End(long end, FrameReading reading, bool steady)
    {
        long length = end - last;
        FrameReading change = reading - before;
        bool counts = steady && wasSteady;
        last = end;
        before = reading;
        wasSteady = steady;

        if (!counts || length < least)
            return null;

        if (count == 0)
            opened = end;

        count++;
        return count > MOST ? null : (length, change);
    }

    /// <summary>
    ///     Returns how many long frames didn't get a line in the minute that is over at the
    ///     timestamp <paramref name="end"/>, once for each minute.
    /// </summary>
    public int TakeLeftOut(long end)
    {
        if (count == 0 || end - opened < minute)
            return 0;

        int leftOut = Math.Max(0, count - MOST);
        count = 0;
        return leftOut;
    }

    /// <summary>
    ///     Returns the line that says how many long frames got none.
    /// </summary>
    public static string DescribeLeftOut(int leftOut)
    {
        return $"[VanillaPlusUI] Long frames left_out={leftOut}";
    }
}
#endif

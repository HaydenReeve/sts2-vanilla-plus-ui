using System;
using System.Diagnostics;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Puts each frame into the bucket for its kind, and hands the bucket over when the kind changes
///     and after each minute of a fight.
/// </summary>
/// <param name="now">
///     The stopwatch's timestamp as the first frame starts.
/// </param>
public sealed class FrameMeter(long now)
{
    /// <summary>
    ///     How many frames to leave out from each switch, load, and loss of focus.
    /// </summary>
    internal const int UNSETTLED = 10;

    private static readonly long minute = 60 * Stopwatch.Frequency;

    private FrameBucket bucket = new(false, false);
    private int collections;
    private int fullCollections;
    private long last = now;
    private long opened = now;
    private TimeSpan paused;
    private int unsettled = UNSETTLED;

    /// <summary>
    ///     Adds the frame that ends at the timestamp <paramref name="end"/>, and returns the bucket it
    ///     closes, if any. A frame that isn't <paramref name="steady"/> is left out, and so are the next
    ///     few.
    /// </summary>
    public FrameBucket? End(long end, ModWork work, bool isOn, bool inFight, bool steady)
    {
        long length = end - last;
        last = end;
        int newCollections = GC.CollectionCount(0) - collections;
        collections += newCollections;
        int newFullCollections = GC.CollectionCount(2) - fullCollections;
        fullCollections += newFullCollections;

        TimeSpan newPause = GC.GetTotalPauseDuration() - paused;
        paused += newPause;

        bool changed = isOn != bucket.IsOn || inFight != bucket.InFight;
        if (changed || !steady)
            unsettled = UNSETTLED;

        if (unsettled > 0)
        {
            unsettled--;
            bucket.Skip();
        }
        else
            bucket.Add(length, work, newCollections, newFullCollections, newPause);

        if (!changed && (!inFight || end - opened < minute))
            return null;

        FrameBucket closed = bucket;
        bucket = new FrameBucket(isOn, inFight);
        opened = end;
        return closed;
    }
}

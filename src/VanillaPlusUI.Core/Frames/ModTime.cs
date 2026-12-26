using System;
using System.Diagnostics;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Debug and play-test builds only: adds up the main-thread time and memory that the mod itself
///     uses in a frame. Work inside other work counts once, under the outer name.
/// </summary>
public static class ModTime
{
    private static long began;
    private static long beganBytes;
    private static int depth;
    private static ModWork frame;

    /// <summary>
    ///     The outermost work in progress, or <see langword="null"/> when it doesn't count.
    /// </summary>
    private static string? outermost;

    /// <summary>
    ///     The thread that counts. No thread has the number zero, so nothing counts before
    ///     <see cref="Start"/>.
    /// </summary>
    private static int thread;

    /// <summary>
    ///     Counts the work of the thread that calls this, and of no other.
    /// </summary>
    public static void Start()
    {
        thread = Environment.CurrentManagedThreadId;
        Take();
    }

    /// <summary>
    ///     Marks the start of work that <paramref name="entry"/> names, or of work that only this build
    ///     does and that doesn't count, when it is <see langword="null"/>.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Enter(string? entry)
    {
        if (Environment.CurrentManagedThreadId != thread || depth++ > 0)
            return;

        outermost = entry;
        beganBytes = GC.GetAllocatedBytesForCurrentThread();
        began = Stopwatch.GetTimestamp();
    }

    /// <summary>
    ///     Marks the end of the work that the last <see cref="Enter"/> started.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Exit()
    {
        long now = Stopwatch.GetTimestamp();
        if (Environment.CurrentManagedThreadId != thread || --depth > 0 || outermost is null)
            return;

        long ticks = now - began;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - beganBytes;
        bool isLongest = frame.Longest is null || ticks > frame.LongestTicks;
        frame = new ModWork(
            frame.Ticks + ticks,
            frame.Bytes + bytes,
            isLongest ? outermost : frame.Longest,
            isLongest ? ticks : frame.LongestTicks
        );
    }

    /// <summary>
    ///     Returns the work since the last call, and starts again from nothing.
    /// </summary>
    public static ModWork Take()
    {
        ModWork taken = frame;
        frame = default(ModWork);
        depth = 0;
        return taken;
    }
}

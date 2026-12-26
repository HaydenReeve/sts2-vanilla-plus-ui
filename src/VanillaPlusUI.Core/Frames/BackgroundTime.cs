#if DEBUG || UAT
using System.Diagnostics;
using System.Threading;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Debug and play-test builds only: adds up the time that the work under
///     <see cref="Code.StaticFields.InBackground"/> takes, without its waits for the main thread.
///     Pieces of work that run at once each count.
/// </summary>
public static class BackgroundTime
{
    private static readonly Lock changes = new();

    /// <summary>
    ///     How many pieces of work are in progress.
    /// </summary>
    private static int running;

    /// <summary>
    ///     The end of each finished piece of work, less the start of every piece.
    /// </summary>
    private static long sum;

    /// <summary>
    ///     The ticks of the stopwatch that all work has taken so far, work in progress included.
    /// </summary>
    public static long Total
    {
        get
        {
            lock (changes)
                return sum + (running * Stopwatch.GetTimestamp());
        }
    }

    /// <summary>
    ///     Marks the start of background work, on any thread.
    /// </summary>
    public static void Enter()
    {
        lock (changes)
        {
            running++;
            sum -= Stopwatch.GetTimestamp();
        }
    }

    /// <summary>
    ///     Marks the end of background work that <see cref="Enter"/> started.
    /// </summary>
    public static void Exit()
    {
        lock (changes)
        {
            running--;
            sum += Stopwatch.GetTimestamp();
        }
    }
}
#endif

#if DEBUG || UAT

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Frames;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Environment = System.Environment;

namespace VanillaPlusUI;

/// <summary>
///     Debug and play-test builds only: logs what the mod costs each frame, on and off, in fights and
///     out of them, and what is known of each long frame. The text is written in the background.
/// </summary>
internal static class FrameLog
{
    private static readonly LongFrameMeter longFrames = new(Stopwatch.GetTimestamp());
    private static readonly FrameMeter meter = new(Stopwatch.GetTimestamp());

    /// <summary>
    ///     Every frame of each kind since the game started. Only <see cref="writing"/> uses it.
    /// </summary>
    private static readonly Dictionary<(bool IsOn, bool InFight), FrameBucket> totals = new();

    /// <summary>
    ///     The ticks that finding long frames has taken in all <see cref="frames"/>.
    /// </summary>
    private static long cost;

    private static long frames;

    private static Task writing = Task.CompletedTask;

    /// <summary>
    ///     Starts to measure each frame, from the main thread.
    /// </summary>
    public static void Attach()
    {
        ModTime.Start();
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame += OnFrame;
    }

    private static void OnFrame()
    {
        try
        {
            Measure();
        }
        catch (Exception ex)
        {
            // A failed log shouldn't switch the display off, or repeat the same error on every
            // frame.
            ((SceneTree)Engine.GetMainLoop()).ProcessFrame -= OnFrame;
            Log.Warn($"[VanillaPlusUI] Stopped measuring frames after an error: {ex}");
        }
    }

    private static void Measure()
    {
        long end = Stopwatch.GetTimestamp();
        ModWork work = ModTime.Take();
        bool isOn = ForecastDisplay.IsOn && !ModEntry.Failsafe.Tripped;
        bool inFight = CombatManager.Instance.IsInProgress;
        bool steady = NGame.Instance?.Transition.InTransition == false && DisplayServer.WindowIsFocused();

        FrameBucket? closed = meter.End(end, work, isOn, inFight, steady);
        if (closed?.Frames > 0)
            Queue(closed);

        long began = Stopwatch.GetTimestamp();
        int leftOut = longFrames.TakeLeftOut(end);
        if (leftOut > 0)
            QueueLeftOut(leftOut);

        if (longFrames.End(end, Read(), steady) is
            { } found)
            Queue(Gather(found.Length, found.Change, work, isOn, inFight));

        cost += Stopwatch.GetTimestamp() - began;
        frames++;
    }

    private static FrameReading Read()
    {
        return new FrameReading(
            Environment.CpuUsage.TotalTime,
            GC.GetTotalPauseDuration(),
            BackgroundTime.Total,
            Count(Performance.Monitor.PipelineCompilationsCanvas),
            Count(Performance.Monitor.PipelineCompilationsMesh)
            + Count(Performance.Monitor.PipelineCompilationsSurface)
            + Count(Performance.Monitor.PipelineCompilationsDraw)
            + Count(Performance.Monitor.PipelineCompilationsSpecialization),
            Count(Performance.Monitor.ObjectResourceCount),
            Count(Performance.Monitor.ObjectNodeCount)
        );
    }

    private static long Count(Performance.Monitor monitor)
    {
        return (long)Performance.GetMonitor(monitor);
    }

    private static LongFrame Gather(long length, FrameReading change, ModWork work, bool isOn, bool inFight)
    {
        CombatState? combat = inFight ? CombatManager.Instance.DebugOnlyGetState() : null;
        return new LongFrame(DateTime.UtcNow, length, change, work, isOn, inFight)
        {
            Round = combat?.RoundNumber,
            Side = combat?.CurrentSide.ToString(),
            Card = ForecastFeed.Previewed?.Id.ToString(),
            // Its kind alone, because its text can name a player.
            Action = RunManager.Instance.ActionExecutor?.CurrentlyRunningAction?.GetType().Name,
            Cost = (double)cost / Math.Max(1, frames),
        };
    }

    // These are apart from the above, where a lambda would allocate on every frame.
    private static void Queue(FrameBucket closed)
    {
        writing = writing.ContinueWith(_ => Write(closed), TaskScheduler.Default);
    }

    private static void Queue(LongFrame frame)
    {
        writing = writing.ContinueWith(_ => Log.Info(frame.Describe()), TaskScheduler.Default);
    }

    private static void QueueLeftOut(int leftOut)
    {
        writing = writing.ContinueWith(_ => Log.Info(LongFrameMeter.DescribeLeftOut(leftOut)), TaskScheduler.Default);
    }

    private static void Write(FrameBucket closed)
    {
        (bool, bool) kind = (closed.IsOn, closed.InFight);
        if (!totals.TryGetValue(kind, out FrameBucket? total))
            totals[kind] = total = new FrameBucket(closed.IsOn, closed.InFight);

        total.Add(closed);
        Log.Info(closed.Describe("window"));
        Log.Info(total.Describe("total"));
    }
}
#endif

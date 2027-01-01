using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;

using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Driver;

/// <summary>
///     A console command that takes one sample per frame, with VSync and the frame cap off, and logs
///     the spread. Scripts call it like any other console command.
/// </summary>
public abstract class MeasureConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string Args => "<frames:int>";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        return args.Length == 1 && int.TryParse(args[0], out int frames) && frames > 0
            ? new CmdResult(MeasureAsync(frames), true, $"Measuring {CmdName} over {frames} frames.")
            : new CmdResult(false, $"Usage: {CmdName} {Args}");
    }

    /// <summary>
    ///     Takes <paramref name="frames"/> samples, one per frame, and logs their spread.
    /// </summary>
    protected abstract Task MeasureAsync(int frames);

    /// <summary>
    ///     Turns off everything that paces frames, then lets the change settle.
    /// </summary>
    private protected static async Task UncapFramesAsync()
    {
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        for (int i = 0; i < 60; i++)
            await NGame.Instance!.AwaitProcessFrame();
    }

    internal static void Report(string label, double[] samples, string unit)
    {
        Array.Sort(samples);
        Log.Info(
            $"[Driver] {label}: n {samples.Length}, median {At(0.5):0.###}, p95 {At(0.95):0.###}, p99 {At(0.99):0.###}, max {samples[^1]:0.###} {unit}"
        );

        return;

        double At(double rank)
        {
            return samples[(int)Math.Ceiling(rank * samples.Length) - 1];
        }
    }
}

/// <summary>
///     Logs the time from each frame to the next.
/// </summary>
public sealed class FramesConsoleCmd : MeasureConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "frames";

    /// <inheritdoc/>
    public override string Description => "Logs the spread of frame times.";

    /// <inheritdoc/>
    protected override async Task MeasureAsync(int frames)
    {
        await UncapFramesAsync();
        double[] times = new double[frames];
        long last = Stopwatch.GetTimestamp();

        for (int i = 0; i < frames; i++)
        {
            await NGame.Instance!.AwaitProcessFrame();
            long now = Stopwatch.GetTimestamp();
            times[i] = Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
            last = now;
        }

        Report("frame time", times, "ms");
    }
}

/// <summary>
///     Logs what one forecast of the current fight costs. A debug build adds the purity check to every
///     forecast, so only a release build gives a fair figure.
/// </summary>
public sealed class ForecastConsoleCmd : MeasureConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "forecast";

    /// <inheritdoc/>
    public override string Description => "Logs the time and memory one forecast takes.";

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        // The same script measures the plain game's frame times, where there is no forecast.
        return DriverEntry.HasDisplay
            ? base.Process(issuingPlayer, args)
            : new CmdResult(true, "Vanilla+ UI is off, so there is no forecast to measure.");
    }

    /// <inheritdoc/>
    protected override async Task MeasureAsync(int frames)
    {
        await UncapFramesAsync();
        double[] times = new double[frames];
        double[] bytes = new double[frames];

        for (int i = 0; i < frames; i++)
        {
            await NGame.Instance!.AwaitProcessFrame();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            bool forecast = ForecastService.TryForecast(TimeSpan.MaxValue) is not null;
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (!forecast)
                throw new InvalidOperationException("There is no forecast to measure.");
        }

        Report("forecast time", times, "ms");
        Report("forecast memory", bytes, "bytes");
    }
}

/// <summary>
///     Logs what the display cost the main thread in each frame since the last call, which can cover a
///     load, cards being played, or a wait. It also says how much of that went on drawing a finished
///     forecast. The first call starts the count.
/// </summary>
public sealed class CostConsoleCmd : AbstractConsoleCmd
{
    private static readonly List<double> draws = new(10_000);
    private static readonly List<(double Milliseconds, long Bytes)> frames = new(200_000);
    private static readonly List<(double Cpu, double Gpu)> renders = new(200_000);

    private static long bytesBefore;
    private static long drawnAt;
    private static (double Milliseconds, long Bytes) frame;
    private static long startedAt;

    /// <inheritdoc/>
    public override string CmdName => "cost";

    /// <inheritdoc/>
    public override string Args => "<label:string>";

    /// <inheritdoc/>
    public override string Description => "Logs what the display cost each frame since the last call.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (!LocalContext.IsMe(issuingPlayer))
            return new CmdResult(true, "Left this copy alone.");

        if (args.Length != 1)
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        if (startedAt == 0)
            Attach();
        else if (frames.Count > 0)
            Report(args[0]);

        draws.Clear();
        frames.Clear();
        renders.Clear();
        return new CmdResult(true, $"Counting from {args[0]}.");
    }

    private static void Attach()
    {
        Harmony harmony = new("VanillaPlusUI.Driver.Cost");

        // Everything the mod does while the game runs starts in one of these, and none of them calls another.
        foreach (MethodInfo entry in new[]
                 {
                     AccessTools.Method(typeof(ForecastFeed), nameof(ForecastFeed.Restart)),
                     AccessTools.Method(typeof(ForecastFeed), "OnFrame"),
                     AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Add)),
                     AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Refresh)),
                     AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Arrange)),
                     AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Point)),
                     AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Leave)),
                     AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.FadeRows)),
                 })
        {
            harmony.Patch(
                entry,
                new HarmonyMethod(typeof(CostConsoleCmd), nameof(Before)),
                new HarmonyMethod(typeof(CostConsoleCmd), nameof(After))
            );
        }

        harmony.Patch(
            AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Show)),
            new HarmonyMethod(typeof(CostConsoleCmd), nameof(BeforeDraw)),
            new HarmonyMethod(typeof(CostConsoleCmd), nameof(AfterDraw))
        );

        startedAt = Stopwatch.GetTimestamp();
        SceneTree tree = (SceneTree)Engine.GetMainLoop();
        Rid screen = tree.Root.GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(screen, true);
        tree.ProcessFrame += () =>
        {
            renders.Add(
                (RenderingServer.ViewportGetMeasuredRenderTimeCpu(screen),
                    RenderingServer.ViewportGetMeasuredRenderTimeGpu(screen))
            );
            frames.Add(frame);
            frame = default((double Milliseconds, long Bytes));
        };
    }

    private static void Before()
    {
        bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        startedAt = Stopwatch.GetTimestamp();
    }

    private static void After()
    {
        frame.Milliseconds += Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        frame.Bytes += GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
    }

    private static void BeforeDraw()
    {
        drawnAt = Stopwatch.GetTimestamp();
    }

    private static void AfterDraw()
    {
        draws.Add(Stopwatch.GetElapsedTime(drawnAt).TotalMilliseconds);
    }

    private static void Report(string label)
    {
        List<(double Milliseconds, long Bytes)> busy = frames.Where(f => f.Milliseconds > 0d).ToList();
        Log.Info($"[Driver] {label}: the display worked in {busy.Count} of {frames.Count} frames");
        MeasureConsoleCmd.Report($"{label}, every frame", frames.Select(f => f.Milliseconds).ToArray(), "ms");
        MeasureConsoleCmd.Report($"{label}, whole screen on the CPU", renders.Select(r => r.Cpu).ToArray(), "ms");
        MeasureConsoleCmd.Report($"{label}, whole screen on the GPU", renders.Select(r => r.Gpu).ToArray(), "ms");
        if (busy.Count == 0)
            return;

        MeasureConsoleCmd.Report($"{label}, working frames", busy.Select(f => f.Milliseconds).ToArray(), "ms");
        MeasureConsoleCmd.Report($"{label}, working frames", busy.Select(f => (double)f.Bytes).ToArray(), "bytes");
        if (draws.Count > 0)
            MeasureConsoleCmd.Report($"{label}, drawing a forecast", draws.ToArray(), "ms");
    }
}

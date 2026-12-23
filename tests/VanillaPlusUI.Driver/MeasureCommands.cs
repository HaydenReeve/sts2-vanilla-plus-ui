using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using Godot;

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;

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

    private protected static void Report(string label, double[] samples, string unit)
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
        return ModManager.GetLoadedMods().Any(m => m.manifest?.id == nameof(VanillaPlusUI))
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
            bool forecast = ForecastService.TryForecast() is not null;
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (!forecast)
                throw new InvalidOperationException("There is no forecast to measure.");
        }

        Log.Info($"[Driver] first forecast: {times[0]:0.###} ms, {bytes[0]:0} bytes");
        Report("forecast time", times, "ms");
        Report("forecast memory", bytes, "bytes");
    }
}

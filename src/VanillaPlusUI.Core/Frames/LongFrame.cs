#if DEBUG || UAT
using System;
using System.Diagnostics;
using System.Globalization;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Debug and play-test builds only: one frame that was long enough to feel, and what is known of
///     it.
/// </summary>
/// <param name="EndedAt">When it ended, in universal time.</param>
/// <param name="Length">
///     How long it took. The unit is ticks of the stopwatch.
/// </param>
/// <param name="Change">How far each count moved in it.</param>
/// <param name="Work">
///     What the mod itself did in it. This is its work on the main thread.
/// </param>
/// <param name="IsOn">Whether the mod was on.</param>
/// <param name="InFight">Whether a fight was in progress.</param>
public sealed record LongFrame
    (DateTime EndedAt, long Length, FrameReading Change, ModWork Work, bool IsOn, bool InFight)
{
    /// <summary>The fight's round as the frame ended.</summary>
    public int? Round { get; init; }

    /// <summary>
    ///     The side whose turn it was as the frame ended.
    /// </summary>
    public string? Side { get; init; }

    /// <summary>
    ///     The identifier of the card that was hovered, held, or aimed as the frame ended.
    /// </summary>
    public string? Card { get; init; }

    /// <summary>
    ///     The kind of the game's action in progress as the frame ended.
    /// </summary>
    public string? Action { get; init; }

    /// <summary>
    ///     What finding long frames has cost the main thread in each frame so far, on average, in ticks of
    ///     the stopwatch.
    /// </summary>
    public double Cost { get; init; }

    /// <summary>
    ///     Returns the frame as one line of <c>key=value</c> pairs, with the time in this computer's zone.
    /// </summary>
    public string Describe()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"[VanillaPlusUI] Long frame at={EndedAt.ToLocalTime():HH:mm:ss.fff} length_ms={Ms(Length):0.00} "
            + $"in={(InFight ? "fight" : "other")} mod={(IsOn ? "on" : "off")} mod_ms={Ms(Work.Ticks):0.0000} "
            + $"worst_entry={Work.Longest ?? "none"} worst_entry_ms={Ms(Work.LongestTicks):0.0000} "
            + $"gc_pause_ms={Change.Paused.TotalMilliseconds:0.00} cpu_ms={Change.Processor.TotalMilliseconds:0.00} "
            + $"background_ms={Ms(Change.Background):0.00} "
            + $"pipelines_canvas={Change.CanvasPipelines} pipelines_other={Change.OtherPipelines} "
            + $"resources={Change.Resources:+0;-0;0} nodes={Change.Nodes:+0;-0;0} "
            + $"round={Round?.ToString(CultureInfo.InvariantCulture) ?? "none"} side={Side ?? "none"} "
            + $"card={Card ?? "none"} action={Action ?? "none"} log_mean_ms={Ms(Cost):0.0000}"
        );
    }

    private static double Ms(double ticks)
    {
        return (ticks * 1000d) / Stopwatch.Frequency;
    }
}
#endif

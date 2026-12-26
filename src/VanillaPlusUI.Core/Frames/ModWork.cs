namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     What the mod itself did on the main thread in one frame.
/// </summary>
/// <param name="Ticks">
///     How long it took, in ticks of the stopwatch.
/// </param>
/// <param name="Bytes">How much it allocated.</param>
/// <param name="Longest">
///     The name of the entry point that took the longest, or <see langword="null"/> when none ran.
/// </param>
/// <param name="LongestTicks">How long that one took.</param>
public readonly record struct ModWork(long Ticks, long Bytes, string? Longest, long LongestTicks);

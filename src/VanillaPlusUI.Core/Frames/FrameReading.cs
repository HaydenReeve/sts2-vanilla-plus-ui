#if DEBUG || UAT
using System;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Debug and play-test builds only: what the runtime, the engine, and the mod have counted so far
///     as a frame ends. It can also be how far each count moved in one frame.
/// </summary>
/// <param name="Processor">
///     The processor time of the whole game process, every thread added up.
/// </param>
/// <param name="Paused">
///     How long garbage collections stopped every thread.
/// </param>
/// <param name="Background">
///     The <see cref="BackgroundTime.Total"/> of the mod's background work.
/// </param>
/// <param name="CanvasPipelines">
///     The pipelines that the engine compiled for 2D drawing.
/// </param>
/// <param name="OtherPipelines">
///     Every other pipeline that the engine compiled. It is for a mesh, a surface, or a draw, or is
///     made in the background to speed up one it has.
/// </param>
/// <param name="Resources">
///     The resources in the engine's cache. It falls as they are freed.
/// </param>
/// <param name="Nodes">
///     The nodes in the scene tree. It falls as they leave.
/// </param>
public readonly record struct FrameReading
(
    TimeSpan Processor,
    TimeSpan Paused,
    long Background,
    long CanvasPipelines,
    long OtherPipelines,
    long Resources,
    long Nodes
)
{
    /// <summary>
    ///     Returns how far each count moved from <paramref name="before"/> to <paramref name="after"/>.
    /// </summary>
    public static FrameReading operator -(FrameReading after, FrameReading before)
    {
        return new FrameReading(
            after.Processor - before.Processor,
            after.Paused - before.Paused,
            after.Background - before.Background,
            after.CanvasPipelines - before.CanvasPipelines,
            after.OtherPipelines - before.OtherPipelines,
            after.Resources - before.Resources,
            after.Nodes - before.Nodes
        );
    }
}
#endif

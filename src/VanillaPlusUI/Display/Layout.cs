using System.Collections.Generic;

using Godot;

using MegaCrit.Sts2.Core.Helpers;

namespace VanillaPlusUI.Display;

/// <summary>
///     Decides where the marks beside a health bar go and what they say. This base stands in for the
///     layouts that aren't built yet: it places the skull, the odds of dying, the <c>?</c>, and the
///     arriving block. In the co-op list the HP number hides most of the bar, so each layout must
///     write a teammate's loss beside it.
/// </summary>
internal abstract class Layout
{
    /// <summary>
    ///     Places one bar's marks. It runs each time the game has set the bar out or a new forecast is
    ///     ready, so it can move the game's own nodes too.
    /// </summary>
    public virtual void Place(BarMarks marks)
    {
        List<Cell> cells = new();

        if (marks.Forecast?.Death is
            { } death)
            cells.Add(new Cell(Art.Skull, death.Certain ? "" : death.Odds) { IconColor = StsColors.red });

        if (marks.Forecast?.NotPreviewed.Count > 0)
            cells.Add(new Cell(Art.Unknown) { IconSize = 36f });

        marks.Row.Show(cells);

        // The row hangs from one point at the bar's right end and grows from there.
        Control row = marks.Row.Node;
        row.SetAnchorsPreset(Control.LayoutPreset.CenterRight);
        row.GrowHorizontal = Control.GrowDirection.End;
        row.GrowVertical = Control.GrowDirection.Both;
        row.OffsetLeft = row.OffsetRight = 4f;
        row.OffsetTop = row.OffsetBottom = 0f;

        Control bar = marks.Bar.HpBarContainer;
        float beside = marks.Creature.Block > 0 ? marks.Arriving.Size.X * 0.6f : 0f;
        marks.Arriving.Scale = Vector2.One * 0.75f;
        marks.Arriving.Position = (bar.Position + new Vector2(beside, (bar.Size.Y / 2f) - 4f))
            - ((marks.Arriving.Size * marks.Arriving.Scale) / 2f);
    }

    /// <summary>
    ///     Puts back every node of the game's that <see cref="Place"/> moved or changed.
    /// </summary>
    public virtual void Restore(BarMarks marks) { }
}

/// <summary>
///     Layout A: a row on the end of each bar that faces the other side.
/// </summary>
internal sealed class BesideTheBarLayout : Layout;

/// <summary>
///     Layout B: the bar as a picture of the round, with one line of text on top of it.
/// </summary>
internal sealed class BarAndCaptionLayout : Layout;

/// <summary>
///     Layout C: your loss on the End Turn button, and everyone else's on their own bar.
/// </summary>
internal sealed class PriceOfEndTurnLayout : Layout;

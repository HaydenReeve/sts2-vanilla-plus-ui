using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Display;

/// <summary>
///     Sets each health bar out as a sum that reads from left to right: the HP now, the bar, the
///     shield, the HP lost after block, and the HP that is left.
/// </summary>
internal sealed class Layout
{
    /// <summary>
    ///     How much smaller the co-op list is than the battlefield.
    /// </summary>
    private const float LIST_SCALE = 0.75f;

    /// <summary>
    ///     How far the game's HP number moves up to sit on the bar's top edge.
    /// </summary>
    private const float HP_LIFT = 14f;

    private const float HP_INSET = 4f;

    /// <summary>
    ///     How far past the bar's end the middle of the shield sits.
    /// </summary>
    private const float SHIELD_OUT = 10f;

    /// <summary>
    ///     How far above its bar a creature's feet reach, which cover its neighbour's line.
    /// </summary>
    private const float FEET = 40f;

    private const float BAR_GAP = 12f;
    private const float LINE_HEIGHT = 30f;
    private const float FONT_SIZE = 24f;

    /// <summary>
    ///     Sets out one bar, where <paramref name="bars"/> holds every bar on screen. It runs each time
    ///     the game has set the bar out or a new forecast is ready, and works from the game's own
    ///     positions each time.
    /// </summary>
    public void Place(BarMarks marks, IReadOnlyList<BarMarks> bars)
    {
        bool inList = marks.Bar.Owner is NMultiplayerPlayerState;
        float scale = inList ? LIST_SCALE : 1f;

        // The list has a name above each bar, so the HP number stays where the game puts it there.
        if (!inList)
            marks.MoveHpNumber(HP_INSET, HP_LIFT);

        Control bar = marks.Bar.HpBarContainer;
        Vector2 shield = marks.MoveShield(bar.Position.X + bar.Size.X + (SHIELD_OUT * scale));

        // The game refreshes bars often, and a font override makes a label lay itself out again.
        if (marks.Arriving.Visible)
        {
            marks.Arriving.AddThemeFontSizeOverride(ThemeConstants.Label.FontSize, (int)(20f * scale));
            marks.Arriving.Position = (shield + (new Vector2(28f, -20f) * scale))
                - (marks.Arriving.Size * new Vector2(1f, 0.5f));
        }

        bool pastShield = marks.Creature.Block > 0 || marks.Arriving.Visible;
        Vector2 start = new(bar.Size.X + ((pastShield ? 40f : 4f) * scale), shield.Y - bar.Position.Y);
        PlaceLine(marks, bars, start, scale);
    }

    /// <summary>
    ///     Puts back every node of the game's that <see cref="Place"/> moved.
    /// </summary>
    public void Restore(BarMarks marks)
    {
        marks.PutBack();
    }

    /// <summary>
    ///     Writes the line that starts at <paramref name="start"/>, measured from the bar's top left
    ///     corner to the middle of the line's left end.
    /// </summary>
    private static void PlaceLine(BarMarks marks, IReadOnlyList<BarMarks> bars, Vector2 start, float scale)
    {
        List<Cell> loss = new();
        List<Cell> end = new();
        if (marks.Forecast is
                { } forecast
            && HasLine(marks))
            Fill(forecast, loss, end, scale);

        List<Cell> cells = [.. loss, .. end];

        if (cells.Count > 0 && !Fits(marks, bars, start, marks.Row.WidthOf(cells)))
        {
            cells = end;
            float width = marks.Row.WidthOf(cells);

            // Between two bars that nearly touch, the result goes on the bar's own top edge instead.
            if (!Fits(marks, bars, start, width))
            {
                Vector2 bar = marks.Bar.HpBarContainer.Size;
                float shield = marks.Creature.Block > 0 ? 24f * scale : 0f;
                start = new Vector2(bar.X - width - shield, (bar.Y / 2f) - HP_LIFT);
            }
        }

        marks.Row.Show(cells);

        Control row = marks.Row.Node;
        row.GrowHorizontal = Control.GrowDirection.End;
        row.GrowVertical = Control.GrowDirection.Both;
        row.OffsetLeft = row.OffsetRight = start.X;
        row.OffsetTop = row.OffsetBottom = start.Y;
    }

    /// <summary>
    ///     Writes the likeliest result. <paramref name="loss"/> takes the part that can go when there is
    ///     no room, and <paramref name="end"/> takes the rest.
    /// </summary>
    private static void Fill(CreatureForecast forecast, List<Cell> loss, List<Cell> end, float scale)
    {
        HpOutcome likeliest = forecast.Likeliest;
        int fontSize = (int)(FONT_SIZE * scale);

        if (likeliest.Loss > 0)
        {
            (Texture2D? icon, Vector2 iconSize) = Art.CauseOf(likeliest);
            loss.Add(new Cell(icon, $"\u2212{likeliest.Loss}") { IconSize = iconSize * scale, FontSize = fontSize });
            loss.Add(new Cell(null, "=") { FontSize = fontSize });

            if (!likeliest.Dies)
            {
                end.Add(
                    new Cell(Art.Heart, $"{likeliest.Hp}")
                    {
                        IconSize = new Vector2(30f, 24f) * scale, FontSize = fontSize,
                    }
                );
            }
        }

        if (forecast.Death is
            { } death)
        {
            end.Add(
                new Cell(Art.Skull, death.Certain ? "" : death.Odds)
                {
                    IconSize = new Vector2(28f, 28f) * scale, IconColor = StsColors.red, FontSize = fontSize,
                }
            );
        }

        if (forecast.NotPreviewed.Count > 0)
            end.Add(new Cell(Art.Unknown) { IconSize = new Vector2(20f, 36f) * scale });
    }

    /// <summary>
    ///     Whether the bar gets a line. The other players stand close together on the battlefield, so
    ///     their lines are in the co-op list, and yours is on the battlefield.
    /// </summary>
    private static bool HasLine(BarMarks marks)
    {
        Creature creature = marks.Creature;
        if (marks.Bar.Owner is NMultiplayerPlayerState)
            return !LocalContext.IsMe(creature);

        return creature.Side == CombatSide.Enemy || LocalContext.IsMe(creature) || LocalContext.IsMe(creature.PetOwner);
    }

    /// <summary>
    ///     Whether a line of <paramref name="width"/> stays on the screen and clear of the bars, feet, and
    ///     powers of the creatures that have lines too.
    /// </summary>
    private static bool Fits(BarMarks marks, IReadOnlyList<BarMarks> bars, Vector2 start, float width)
    {
        Control bar = marks.Bar.HpBarContainer;
        Rect2 line = bar.GetGlobalTransformWithCanvas()
            * new Rect2(start.X, start.Y - (LINE_HEIGHT / 2f), width, LINE_HEIGHT);

        if (line.End.X > bar.GetViewportRect().Size.X)
            return false;

        return !bars.Any(other =>
            other != marks
            && GodotObject.IsInstanceValid(other.Bar)
            && other.Bar.Owner is not NMultiplayerPlayerState
            && other.Creature.IsAlive
            && HasLine(other)
            && AreaOf(other).Intersects(line)
        );
    }

    private static Rect2 AreaOf(BarMarks marks)
    {
        Control bar = marks.Bar.HpBarContainer;
        float powers = marks.Creature.Powers.Any(p => p.IsVisible) ? 45f : 0f;
        return bar.GetGlobalTransformWithCanvas()
            * new Rect2(-BAR_GAP, -FEET, bar.Size.X + BAR_GAP, bar.Size.Y + FEET + powers);
    }
}

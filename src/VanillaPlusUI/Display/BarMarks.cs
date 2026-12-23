using System;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes.Combat;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Display;

/// <summary>
///     What the mod draws on one health bar, on the battlefield or in the co-op list. It marks the HP
///     that will go, and holds the nodes a layout fills and places.
/// </summary>
internal sealed class BarMarks
{
    private const float ALIVE_WIDTH = 12f;
    private const float FILL_INSET = 10f;

    private readonly NinePatchRect certain;
    private readonly NinePatchRect fill;
    private readonly NinePatchRect possible;

    private float FullWidth => Bar.HpBarContainer.Size.X - FILL_INSET;

    /// <summary>The game's health bar.</summary>
    public NHealthBar Bar { get; }

    /// <summary>The creature the bar belongs to.</summary>
    public Creature Creature { get; }

    /// <summary>
    ///     What the round does to the creature, or <see langword="null"/> while there is no forecast.
    /// </summary>
    public CreatureForecast? Forecast { get; private set; }

    /// <summary>
    ///     A small copy of the game's shield that reads <c>+N</c> for block that arrives before the
    ///     enemies attack. The layout places it.
    /// </summary>
    public Control Arriving { get; }

    /// <summary>
    ///     A row beside the bar for the layout to fill and place.
    /// </summary>
    public IconRow Row { get; }

    public BarMarks(NHealthBar bar, Creature creature)
    {
        Bar = bar;
        Creature = creature;

        fill = bar.GetNode<NinePatchRect>("%HpForeground");
        certain = NewSlice();
        possible = NewSlice();
        possible.Material = Art.Stripes;

        Arriving = (Control)bar.GetNode("%BlockContainer").Duplicate();
        Arriving.Visible = false;
        bar.AddChild(Arriving);

        Row = new IconRow(bar.GetNode<MegaLabel>("%HpLabel"));
        bar.HpBarContainer.AddChild(Row.Node);
    }

    /// <summary>
    ///     Draws <paramref name="forecast"/>, or nothing when it is <see langword="null"/>. The game sets
    ///     the bar out again whenever anything changes, so this runs after it each time.
    /// </summary>
    public void Draw(CreatureForecast? forecast)
    {
        Forecast = Creature.IsAlive && !Creature.HpDisplay.IsInfinite() ? forecast : null;
        Cover(possible, Forecast?.WorstHp);
        Cover(certain, Forecast?.BestHp);

        int arriving = Forecast?.Likeliest.BlockArriving ?? 0;
        Arriving.Visible = arriving > 0;
        if (arriving > 0)
            Arriving.GetNode<MegaLabel>("BlockLabel").SetTextAutoSize($"+{arriving}");
    }

    /// <summary>
    ///     Covers the part of the fill above <paramref name="hp"/>. What the game marks for Poison or a
    ///     Doom death isn't part of the fill, so it stays as it is.
    /// </summary>
    private void Cover(Control slice, int? hp)
    {
        slice.Visible = hp is not null && fill.Visible && WidthOf(hp.Value) < FullWidth + fill.OffsetRight;
        if (!slice.Visible)
            return;

        slice.OffsetLeft = WidthOf(hp!.Value);
        slice.OffsetRight = fill.OffsetRight;
    }

    /// <summary>
    ///     How far the game fills the bar for <paramref name="hp"/>.
    /// </summary>
    private float WidthOf(int hp)
    {
        return hp > 0 ? Math.Max(ALIVE_WIDTH, (FullWidth * hp) / Creature.MaxHp) : 0f;
    }

    /// <summary>
    ///     Creates a slice in the shape of the game's fill, which is flat on the left and pointed on the
    ///     right. It goes straight above the fill, under any slice made before it.
    /// </summary>
    private NinePatchRect NewSlice()
    {
        NinePatchRect slice = (NinePatchRect)fill.Duplicate();
        slice.ClipChildren = CanvasItem.ClipChildrenMode.Disabled;
        slice.SelfModulate = Art.Orange;
        slice.Visible = false;
        // The slice for a small loss is no wider than its point, and grows over the HP that stays.
        slice.PatchMarginLeft = 0;
        slice.GrowHorizontal = Control.GrowDirection.Begin;
        fill.AddSibling(slice);
        return slice;
    }
}

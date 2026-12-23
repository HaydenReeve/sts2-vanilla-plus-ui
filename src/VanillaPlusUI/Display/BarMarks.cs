using System;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Powers;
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

    /// <summary>
    ///     The game's field for where the shield rests, which its animation for new block ends on.
    /// </summary>
    private static readonly StringName shieldRest = "_originalBlockPosition";

    /// <summary>
    ///     The game's field for its animation for new block.
    /// </summary>
    private static readonly StringName shieldTween = "_blockTween";

    private readonly NinePatchRect certain;
    private readonly NinePatchRect fill;
    private readonly Vector2 gameHpOffsets;
    private readonly MegaLabel hpNumber;
    private readonly NinePatchRect possible;
    private readonly Control shield;

    private float gameShieldX;
    private float movedShieldX = float.NaN;

    private float FullWidth => Bar.HpBarContainer.Size.X - FILL_INSET;

    /// <summary>The game's health bar.</summary>
    public NHealthBar Bar { get; }

    /// <summary>The creature the bar belongs to.</summary>
    public Creature Creature { get; }

    /// <summary>
    ///     What the round does to the creature, or <see langword="null"/> when there is nothing to draw.
    /// </summary>
    public CreatureForecast? Forecast { get; private set; }

    /// <summary>
    ///     Reads <c>+N</c>, in the style of the shield's number, for block that arrives before the enemies
    ///     attack. The text ends at the node's right edge. The layout places it.
    /// </summary>
    public MegaLabel Arriving { get; }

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

        hpNumber = bar.GetNode<MegaLabel>("%HpLabel");
        gameHpOffsets = new Vector2(hpNumber.OffsetLeft, hpNumber.OffsetTop);
        shield = bar.GetNode<Control>("%BlockContainer");

        Arriving = (MegaLabel)bar.GetNode("%BlockLabel").Duplicate();
        Arriving.AutoSizeEnabled = false;
        Arriving.HorizontalAlignment = HorizontalAlignment.Right;
        Arriving.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        Arriving.Size = new Vector2(80f, 30f);
        Arriving.Visible = false;
        bar.AddChild(Arriving);

        Row = new IconRow(hpNumber);
        bar.HpBarContainer.AddChild(Row.Node);
    }

    /// <summary>
    ///     Draws <paramref name="forecast"/>, or nothing when it is <see langword="null"/>. The game sets
    ///     the bar out again whenever anything changes, so this runs after it each time.
    /// </summary>
    public void Draw(CreatureForecast? forecast)
    {
        Forecast = Creature.IsAlive && !Creature.HpDisplay.IsInfinite() ? forecast : null;

        // The game takes its Poison mark off the fill, and hides the fill when Poison or Doom kills.
        int filled = Creature.CurrentHp - (Creature.GetPower<PoisonPower>()?.CalculateTotalDamageNextTurn() ?? 0);
        Cover(possible, Forecast?.WorstHp, filled);
        Cover(certain, Forecast?.BestHp, filled);

        int arriving = Forecast?.Likeliest.BlockArriving ?? 0;
        Arriving.Visible = arriving > 0;
        if (arriving > 0)
            Arriving.Text = $"+{arriving}";
    }

    /// <summary>
    ///     Moves the game's HP number to the bar's left end, <paramref name="inset"/> from it, and
    ///     <paramref name="lift"/> above where the game puts it.
    /// </summary>
    public void MoveHpNumber(float inset, float lift)
    {
        hpNumber.HorizontalAlignment = HorizontalAlignment.Left;
        SetHpOffsets(gameHpOffsets + new Vector2(inset, -lift));
    }

    /// <summary>
    ///     Moves the middle of the game's shield to <paramref name="middle"/>, at the height the game
    ///     gives it. Returns where the middle rests, because the shield can still be dropping in.
    /// </summary>
    public Vector2 MoveShield(float middle)
    {
        Vector2 rest = Bar.Get(shieldRest).AsVector2();
        // The game writes its own place back when it sets the creature's bounds.
        // ReSharper disable once CompareOfFloatsByEqualityOperator
        if (rest.X != movedShieldX)
            gameShieldX = rest.X;

        movedShieldX = middle - (shield.Size.X / 2f);
        SetShieldX(movedShieldX);
        return new Vector2(middle, rest.Y + (shield.Size.Y / 2f));
    }

    /// <summary>
    ///     Puts the game's HP number and shield back where the game has them.
    /// </summary>
    public void PutBack()
    {
        hpNumber.HorizontalAlignment = HorizontalAlignment.Center;
        SetHpOffsets(gameHpOffsets);

        if (float.IsNaN(movedShieldX))
            return;

        SetShieldX(gameShieldX);
        movedShieldX = float.NaN;
    }

    private void SetHpOffsets(Vector2 offsets)
    {
        hpNumber.OffsetBottom += offsets.Y - hpNumber.OffsetTop;
        hpNumber.OffsetTop = offsets.Y;
        hpNumber.OffsetLeft = offsets.X;
    }

    /// <summary>
    ///     Rests the shield at <paramref name="x"/>. The game's animation for new block carries it to
    ///     where it rested when the animation began, so a new place ends the animation there at once.
    /// </summary>
    private void SetShieldX(float x)
    {
        Vector2 last = Bar.Get(shieldRest).AsVector2();
        Vector2 rest = last with { X = x };
        Bar.Set(shieldRest, rest);
        shield.Position = shield.Position with { X = x };

        Tween? tween = Bar.Get(shieldTween).As<Tween?>();
        if (rest == last || tween?.IsValid() != true)
            return;

        tween.Kill();
        shield.Position = rest;
        shield.Modulate = shield.Modulate with { A = 1f };
    }

    /// <summary>
    ///     Covers the part of the fill above <paramref name="hp"/>, where the fill stands for
    ///     <paramref name="filled"/> HP. It compares HP and not widths, which round differently from the
    ///     game's and are all the same at the lowest HP.
    /// </summary>
    private void Cover(Control slice, int? hp, int filled)
    {
        slice.Visible = fill.Visible && hp < filled;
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

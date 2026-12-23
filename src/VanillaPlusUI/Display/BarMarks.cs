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
    public static readonly StringName ShieldRest = "_originalBlockPosition";

    /// <summary>
    ///     The game's field for its animation for new block.
    /// </summary>
    private static readonly StringName shieldTween = "_blockTween";

    private readonly NinePatchRect certain;
    private readonly ChangeStrip change;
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
    ///     The fill of the game's shield, and the block still to come above it.
    /// </summary>
    public ShieldFill Shield { get; }

    /// <summary>
    ///     A row beside the bar for the layout to fill and place.
    /// </summary>
    public IconRow Row { get; }

    public BarMarks(NHealthBar bar, Creature creature)
    {
        Bar = bar;
        Creature = creature;

        fill = bar.GetNode<NinePatchRect>("%HpForeground");
        change = new ChangeStrip(bar, fill);
        certain = NewSlice();
        possible = NewSlice();
        possible.Material = Art.Stripes;

        hpNumber = bar.GetNode<MegaLabel>("%HpLabel");
        gameHpOffsets = new Vector2(hpNumber.OffsetLeft, hpNumber.OffsetTop);
        shield = bar.GetNode<Control>("%BlockContainer");

        Shield = new ShieldFill(bar, creature);

        Row = new IconRow(hpNumber);
        bar.HpBarContainer.AddChild(Row.Node);
    }

    /// <summary>
    ///     Draws <paramref name="forecast"/>, or nothing when it is <see langword="null"/>. While a card
    ///     is hovered, <paramref name="before"/> is the forecast without it. The game sets the bar out
    ///     again whenever anything changes, so this runs after it each time.
    /// </summary>
    public void Draw(CreatureForecast? forecast, CreatureForecast? before)
    {
        Forecast = Creature.IsAlive && !Creature.HpDisplay.IsInfinite() ? forecast : null;

        // The game takes its Poison mark off the fill, and hides the fill when Poison or Doom kills.
        int filled = Creature.CurrentHp - (Creature.GetPower<PoisonPower>()?.CalculateTotalDamageNextTurn() ?? 0);
        Cover(possible, Forecast?.WorstHp, filled);
        Cover(certain, Forecast?.BestHp, filled);

        LightChange(before?.Likeliest.Hp, Forecast?.Likeliest.Hp, filled);
        Shield.Refresh();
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
        Vector2 rest = Bar.Get(ShieldRest).AsVector2();
        // The game writes its own place back when it sets the creature's bounds.
        // ReSharper disable once CompareOfFloatsByEqualityOperator
        if (rest.X != movedShieldX)
            gameShieldX = rest.X;

        movedShieldX = middle - (shield.Size.X / 2f);
        SetShieldX(movedShieldX);
        return new Vector2(middle, rest.Y + (shield.Size.Y / 2f));
    }

    /// <summary>
    ///     Puts the game's own shield and bar back at once, wherever a layout has them.
    /// </summary>
    public void StopMotion()
    {
        change.PutBack();
        Shield.PutBack();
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
        Vector2 last = Bar.Get(ShieldRest).AsVector2();
        Vector2 rest = last with { X = x };
        Bar.Set(ShieldRest, rest);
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
    ///     Lights up the part of the fill between the HP the creature would end on without the hovered
    ///     card and with it.
    /// </summary>
    private void LightChange(int? from, int? to, int filled)
    {
        // The game's Poison mark covers what is above the fill.
        int first = Math.Min(from ?? 0, filled);
        int last = Math.Min(to ?? 0, filled);

        if (fill.Visible && from is not null && to is not null && first != last)
            change.Light((first, WidthOf(first)), (last, WidthOf(last)));
        else
            change.GoBack();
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

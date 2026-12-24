using System;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Display;

/// <summary>
///     What the mod draws on one health bar, beside a creature or in the co-op list: the HP that will
///     go, the shield at the bar's right end, the HP number, and the line.
/// </summary>
internal sealed class BarMarks
{
    private const float ALIVE_WIDTH = 12f;
    private const float FILL_INSET = 10f;

    private readonly NinePatchRect certain;
    private readonly ChangeStrip change;
    private readonly NinePatchRect fill;
    private readonly HpNumber hpNumber;
    private readonly Line line;
    private readonly NinePatchRect possible;
    private readonly Shield shield;
    private readonly LineSize size;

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
    ///     The game's HP number, whose font every other number takes.
    /// </summary>
    public MegaLabel HpLabel { get; }

    /// <summary>
    ///     Whether the bar is in the co-op list, and not beside a creature.
    /// </summary>
    public bool Listed => Bar.Owner is NMultiplayerPlayerState;

    public BarMarks(NHealthBar bar, Creature creature)
    {
        Bar = bar;
        Creature = creature;

        fill = bar.GetNode<NinePatchRect>("%HpForeground");
        change = new ChangeStrip(bar, fill);
        certain = NewSlice();
        possible = NewSlice();
        possible.Material = Art.Stripes;

        size = Listed ? LineSize.Listed : LineSize.Beside;
        HpLabel = bar.GetNode<MegaLabel>("%HpLabel");
        hpNumber = new HpNumber(HpLabel, Listed);
        shield = new Shield(bar, creature);
        line = new Line(bar.HpBarContainer, HpLabel, size);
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
    }

    /// <summary>
    ///     Sets out everything beside the bar, after <see cref="Draw"/>. <paramref name="block"/> is what
    ///     the shield says, <paramref name="hold"/> is the share of it that keeps its colours, and
    ///     <paramref name="room"/> is how far past the bar's right end the line can reach.
    /// </summary>
    public void Place(LineText? text, int block, bool blockFromCard, float hold, float room)
    {
        Control bar = Bar.HpBarContainer;
        float middle = bar.Size.Y / 2f;
        bool hasShield = shield.Show(
            block,
            blockFromCard,
            hold,
            bar.Position + new Vector2(bar.Size.X + size.ShieldOut, middle + 0.5f)
        );
        hpNumber.Show(
            Forecast is
            {
                WorstHp: > 0 and var worst,
            }
            && worst < Creature.CurrentHp
                ? EndOf(worst)
                : null
        );
        line.Show(text, new Vector2(bar.Size.X, middle), hasShield, room);
    }

    /// <summary>
    ///     Puts back at once everything of the game's that moved, and hides the rest.
    /// </summary>
    public void PutBack()
    {
        change.PutBack();
        shield.PutBack();
        hpNumber.PutBack();
        line.Show(null, Vector2.Zero, false, 0f);
    }

    /// <summary>
    ///     Returns where <paramref name="hp"/> ends on the bar, from its left end. What stays is never too
    ///     short to see, and neither is what goes.
    /// </summary>
    private float EndOf(int hp)
    {
        const float LEFT = FILL_INSET / 2f;
        const float LEAST_LOSS = 6f;
        float now = LEFT + WidthOf(Creature.CurrentHp);
        float kept = Math.Max(Math.Min(ALIVE_WIDTH, now - LEFT), LEFT + ((FullWidth * hp) / Creature.MaxHp));
        return Math.Min(kept, now - LEAST_LOSS);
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

using System;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Display;

/// <summary>
///     What the mod draws on one health bar, beside a creature or in the co-op list: the paint on the
///     bar, the shield at its right end, the HP number, the line, and the powers under it.
/// </summary>
internal sealed class BarMarks
{
    /// <summary>
    ///     How far around the bar the mouse still points at it.
    /// </summary>
    private const float REACH = 5f;

    /// <summary>
    ///     How far past the bar's end the shield reaches.
    /// </summary>
    private const float SHIELD = 30f;

    /// <summary>
    ///     How tall the game's bar is, and its border above the fill and below it.
    /// </summary>
    private const float HIGH = 16f;

    /// <inheritdoc cref="HIGH"/>
    private const float BORDER = 3f;

    /// <summary>
    ///     How much taller than the game's a bar beside a creature is, so that a change in HP is easy to
    ///     see. The rows of the co-op list have no room for it.
    /// </summary>
    private const float TALLER = 1.9f;

    private readonly Control blockOutline;
    private readonly Control doom;
    private readonly DrainedBar drained;
    private readonly Control fill;
    private readonly Control fillArea;
    private readonly HitArea? hitArea;
    private readonly HpNumber hpNumber;
    private readonly Line line;
    private readonly PowerRows? powers;
    private readonly Shield shield;
    private readonly LineSize size;

    private BarShape Shape => new(Bar.HpBarContainer.Size.X, Creature.CurrentHp, Creature.MaxHp);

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
    ///     The area of the line on the screen, from the bar's right end and its middle line.
    /// </summary>
    public Rect2 LineArea
    {
        get
        {
            Vector2 scale = Bar.HpBarContainer.GetGlobalTransformWithCanvas().Scale;
            return new Rect2(line.Area.Position * scale, line.Area.Size * scale);
        }
    }

    /// <summary>
    ///     Whether the bar is in the co-op list, and not beside a creature.
    /// </summary>
    public bool Listed => Bar.Owner is NMultiplayerPlayerState;

    /// <summary>
    ///     Adds the marks to <paramref name="bar"/>, which the game has given to
    ///     <paramref name="creature"/>. They <see cref="Fit"/> it.
    /// </summary>
    public BarMarks(NHealthBar bar, Creature creature)
    {
        Bar = bar;
        Creature = creature;

        blockOutline = bar.GetNode<Control>("%BlockOutline");
        doom = bar.GetNode<Control>("%DoomForeground");
        fill = bar.GetNode<Control>("%HpForeground");
        fillArea = bar.GetNode<Control>("%HpForegroundContainer");

        size = Listed ? LineSize.Listed : LineSize.Beside;
        HpLabel = bar.GetNode<MegaLabel>("%HpLabel");
        drained = new DrainedBar(bar.HpBarContainer, fillArea, HpLabel);
        hpNumber = new HpNumber(HpLabel, Listed);
        shield = new Shield(bar, creature);
        line = new Line(bar.HpBarContainer, HpLabel, size);
        // A row of the co-op list has no powers, and the mouse points at the whole of it.
        if (Listed)
            return;

        hitArea = new HitArea(bar);
        powers = new PowerRows(bar, bar.Owner.GetNode<NPowerContainer>("%PowerContainer"));
    }

    /// <summary>
    ///     Whether <paramref name="bar"/> is where the game puts one: beside a creature or in the co-op
    ///     list. Another mod can put the game's bar on a panel of its own, without the power icons and the
    ///     room that the marks need, and such a bar stays as it is.
    /// </summary>
    public static bool Fit(NHealthBar bar)
    {
        return bar.Owner is NCreatureStateDisplay or NMultiplayerPlayerState;
    }

    /// <summary>
    ///     Draws <paramref name="forecast"/>, or nothing when it is <see langword="null"/>. While a card
    ///     is hovered, <paramref name="before"/> is the forecast without it. The game sets the bar out
    ///     again whenever anything changes, so this runs after it each time.
    /// </summary>
    public void Draw(CreatureForecast? forecast, CreatureForecast? before)
    {
        Forecast = Creature.IsAlive && !Creature.HpDisplay.IsInfinite() ? forecast : null;
        if (!Listed)
            Stretch(TALLER);

        drained.Show(
            Forecast is not null && Forecast.WorstHp != Creature.CurrentHp ? StateOf(Forecast, before) : null
        );
    }

    /// <summary>
    ///     Sets out everything beside the bar and under it, after <see cref="Draw"/>.
    ///     <paramref name="block"/> is what the shield says, <paramref name="hold"/> is the share of it
    ///     that keeps its colours, and <paramref name="room"/> is how far past the bar's right end the
    ///     line can reach.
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
                ? Shape.EndOf(worst)
                : null
        );
        Vector2 end = new(bar.Size.X, middle);
        line.Show(text, end, hasShield, room);
        powers?.Arrange();

        // Without a line, its area is a point on the bar.
        hitArea?.Show(
            new Rect2(bar.Position, bar.Size)
                .GrowIndividual(REACH, REACH, hasShield ? SHIELD : 0f, REACH)
                .Merge(new Rect2(bar.Position + end + line.Area.Position, line.Area.Size))
        );
    }

    /// <summary>
    ///     Sets the power icons out again if they are in <paramref name="container"/>.
    /// </summary>
    public void Arrange(NPowerContainer container)
    {
        if (powers?.Container == container)
            powers.Arrange();
    }

    /// <summary>
    ///     Puts back at once everything of the game's that moved, and hides the rest. A part that fails
    ///     doesn't stop the others.
    /// </summary>
    public void PutBack()
    {
        Action[] parts =
        [
            () => Stretch(1f), () => powers?.PutBack(), () => hitArea?.PutBack(), shield.PutBack,
            hpNumber.PutBack, () => drained.Show(null), () => line.Show(null, Vector2.Zero, false, 0f),
        ];
        foreach (Action part in parts)
            ModEntry.Failsafe.Attempt(part);
    }

    /// <summary>
    ///     Makes the bar <paramref name="times"/> as tall as the game's, about its middle line.
    /// </summary>
    private void Stretch(float times)
    {
        Control bar = Bar.HpBarContainer;
        bar.Position = bar.Position with { Y = (HIGH * (1f - times)) / 2f };
        bar.Size = bar.Size with { Y = HIGH * times };
        fillArea.OffsetTop = BORDER * times;
        fillArea.OffsetBottom = -BORDER * times;
    }

    private DrainedBarState StateOf(CreatureForecast forecast, CreatureForecast? before)
    {
        // Only an effect that kills hides the game's own fill, and Poison that kills hides Doom too.
        Lethal lethal = fill.Visible ? Lethal.None : doom.Visible ? Lethal.Doom : Lethal.Poison;
        bool saves = Creature.Side == CombatSide.Player && before?.WorstHp < forecast.WorstHp;
        return new DrainedBarState(
            Shape,
            forecast.WorstHp,
            forecast.BestHp,
            saves ? before!.WorstHp : null,
            Creature.GetPower<PoisonPower>()?.CalculateTotalDamageNextTurn() ?? 0,
            blockOutline.Visible,
            lethal
        );
    }
}

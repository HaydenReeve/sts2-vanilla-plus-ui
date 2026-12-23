using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rooms;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Display;

/// <summary>
///     Draws the last finished forecast through the chosen layout. Without a layout the game looks as
///     it does without the mod.
/// </summary>
internal static class ForecastDisplay
{
    private static readonly Color dimmed = new(1f, 1f, 1f, 0.4f);

    private static readonly List<TextureRect> badges = new();
    private static readonly List<BarMarks> bars = new();
    private static IReadOnlyDictionary<CreatureId, CreatureForecast>? shown;

    /// <summary>
    ///     The layout in use, or <see langword="null"/> for the plain game.
    /// </summary>
    public static Layout? Layout { get; private set; } = new BesideTheBarLayout();

    /// <summary>
    ///     Switches to <paramref name="layout"/>, or to the plain game when it is <see langword="null"/>.
    /// </summary>
    public static void Use(Layout? layout)
    {
        Show(null);
        foreach (BarMarks marks in bars)
            Layout?.Restore(marks);

        Layout = layout;

        foreach (BarMarks marks in bars)
        {
            if (marks.Bar.Owner is NMultiplayerPlayerState)
                marks.Bar.FadeOutHpLabel(0f, 0f);
        }

        ForecastFeed.Restart();
    }

    /// <summary>
    ///     Shows <paramref name="forecasts"/>, or clears the marks when it is <see langword="null"/>.
    /// </summary>
    public static void Show(IReadOnlyDictionary<CreatureId, CreatureForecast>? forecasts)
    {
        shown = forecasts;
        bars.RemoveAll(b => !GodotObject.IsInstanceValid(b.Bar));
        foreach (BarMarks marks in bars)
            Draw(marks);

        foreach (NCreature creature in NCombatRoom.Instance?.CreatureNodes ?? [])
        {
            Color color = ForecastOf(creature.Entity)?.NeverActs == true ? dimmed : Colors.White;
            foreach (NIntent intent in creature.IntentContainer.GetChildren().OfType<NIntent>())
                intent.Modulate = color;
        }

        MarkSources();
    }

    /// <summary>
    ///     Marks every creature as not previewed, for when the forecast failed.
    /// </summary>
    public static void ShowNotPreviewed()
    {
        Show(
            (NCombatRoom.Instance?.CreatureNodes ?? []).ToDictionary(
                c => CreatureMap.IdOf(c.Entity),
                c => new CreatureForecast([new HpOutcome(c.Entity.CurrentHp, 1d, [])])
                {
                    NotPreviewed = [CreatureForecast.EVERYTHING],
                }
            )
        );
    }

    /// <summary>
    ///     Starts to draw on <paramref name="bar"/>, which the game has just given to
    ///     <paramref name="creature"/>.
    /// </summary>
    public static void Add(NHealthBar bar, Creature creature)
    {
        bars.Add(new BarMarks(bar, creature));
    }

    /// <summary>
    ///     Draws the marks on <paramref name="bar"/> again, after the game has set it out.
    /// </summary>
    public static void Refresh(NHealthBar bar)
    {
        foreach (BarMarks marks in bars)
        {
            if (marks.Bar == bar)
                Draw(marks);
        }
    }

    /// <summary>
    ///     Whether <paramref name="bar"/> keeps its HP number on show. The game shows it in the co-op list
    ///     only while the mouse is over the player.
    /// </summary>
    public static bool KeepsHpNumber(NHealthBar bar)
    {
        return Layout is not null && bar.Owner is NMultiplayerPlayerState entry && !LocalContext.IsMe(entry.Player);
    }

    /// <summary>
    ///     Puts a <c>?</c> on the icon of each power and relic that isn't previewed.
    /// </summary>
    private static void MarkSources()
    {
        foreach (TextureRect badge in badges.Where(GodotObject.IsInstanceValid))
            badge.QueueFree();

        badges.Clear();

        foreach (NCreature creature in NCombatRoom.Instance?.CreatureNodes ?? [])
        {
            if (ForecastOf(creature.Entity)?.NotPreviewed is not
                {
                    Count: > 0,
                } sources)
                continue;

            foreach (NPower power in creature.GetNode("%HealthBar/%PowerContainer").GetChildren().OfType<NPower>())
            {
                if (sources.Contains(power.Model.Id.ToString()))
                    AddBadge(power);
            }

            if (!LocalContext.IsMe(creature.Entity))
                continue;

            foreach (NRelicInventoryHolder holder in NRun.Instance!.GlobalUi.RelicInventory.RelicNodes)
            {
                if (sources.Contains(holder.Relic.Model.Id.ToString()))
                    AddBadge(holder);
            }
        }
    }

    private static void AddBadge(Control icon)
    {
        TextureRect badge = new()
        {
            Texture = Art.Unknown,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            Size = icon.Size * 0.75f,
            Position = icon.Size * new Vector2(0.5f, -0.2f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        icon.AddChild(badge);
        badges.Add(badge);
    }

    private static void Draw(BarMarks marks)
    {
        marks.Draw(ForecastOf(marks.Creature));
        Layout?.Place(marks);
    }

    private static CreatureForecast? ForecastOf(Creature creature)
    {
        return CreatureMap.TryIdOf(creature) is
            { } id
            ? shown?.GetValueOrDefault(id)
            : null;
    }
}

using System.Collections.Generic;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rooms;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Display;

/// <summary>
///     Draws the last finished forecast through the layout. Without a layout the game looks as it does
///     without the mod.
/// </summary>
internal static class ForecastDisplay
{
    private static readonly Color dimmed = new(1f, 1f, 1f, 0.4f);

    /// <summary>
    ///     Every node <see cref="Add"/> put on a bar.
    /// </summary>
    private static readonly List<Node> added = new();

    private static readonly List<TextureRect> badges = new();
    private static readonly List<BarMarks> bars = new();

    /// <summary>
    ///     The round without the hovered card, or <see langword="null"/> when none is hovered.
    /// </summary>
    private static IReadOnlyDictionary<CreatureId, CreatureForecast>? shownBefore;

    private static Layout? resting;
    private static IReadOnlyDictionary<CreatureId, CreatureForecast>? shown;

    /// <summary>
    ///     The layout in use, or <see langword="null"/> for the plain game.
    /// </summary>
    public static Layout? Layout { get; private set; } = new();

    /// <summary>
    ///     Why the hovered card has no preview, or <see langword="null"/> when it has one, when it can't
    ///     be played as it is aimed, and when no card is hovered. Without it, a refused card looks like
    ///     one that changes nothing.
    /// </summary>
    public static Refusal? Refused { get; private set; }

    /// <summary>
    ///     Switches to <paramref name="layout"/>, or to the plain game when it is <see langword="null"/>.
    /// </summary>
    public static void Use(Layout? layout)
    {
        Show(null);
        Layout? last = Layout;
        Layout = layout;
        foreach (BarMarks marks in bars)
            PutBack(marks, last);

        ForecastFeed.Restart();
    }

    /// <summary>
    ///     Switches between the plain game and the layout last in use.
    /// </summary>
    public static void Toggle()
    {
        Layout? next = Layout is null ? resting : null;
        resting = Layout;
        Use(next);
        Log.Info($"[VanillaPlusUI] Switched {(next is null ? "off" : "on")} by key.");
    }

    /// <summary>
    ///     Puts the mod on every bar on screen, after <see cref="Remove"/> took it off.
    /// </summary>
    public static void AddAll()
    {
        foreach (NHealthBar bar in NRun.Instance?.FindChildren("*", owned: false).OfType<NHealthBar>() ?? [])
        {
            if (Traverse.Create(bar).Field<Creature?>("_creature").Value is
                { } creature)
                Add(bar, creature);
        }

        Use(new Layout());
    }

    /// <summary>
    ///     Takes the mod off every bar. A step that fails doesn't stop the rest.
    /// </summary>
    public static void Remove()
    {
        Layout? last = Layout;
        Layout = null;
        ModEntry.Failsafe.Attempt(() => Show(null));
        foreach (BarMarks marks in bars.Where(b => GodotObject.IsInstanceValid(b.Bar)))
            ModEntry.Failsafe.Attempt(() => PutBack(marks, last));

        foreach (Node node in added.Where(GodotObject.IsInstanceValid))
            node.QueueFree();

        bars.Clear();
        added.Clear();
    }

    /// <summary>
    ///     Shows <paramref name="forecasts"/>, or clears the marks when it is <see langword="null"/>. For
    ///     a hovered card, <paramref name="forecasts"/> is the round after the card and
    ///     <paramref name="withoutCard"/> is the round before it, and each bar lights up the HP that
    ///     differs. The next call without it lets go of the card. <paramref name="refused"/> says why a
    ///     hovered card has no forecast of its own.
    /// </summary>
    public static void Show(
        IReadOnlyDictionary<CreatureId, CreatureForecast>? forecasts,
        IReadOnlyDictionary<CreatureId, CreatureForecast>? withoutCard = null,
        Refusal? refused = null
    )
    {
        Refused = refused;
        shown = forecasts;
        shownBefore = withoutCard;

        foreach (TextureRect badge in badges.Where(GodotObject.IsInstanceValid))
            badge.QueueFree();

        badges.Clear();

        foreach (NCreature creature in NCombatRoom.Instance?.CreatureNodes ?? [])
        {
            CreatureForecast? forecast = ForecastOf(creature.Entity);
            Color color = forecast?.NeverActs == true ? dimmed : Colors.White;
            foreach (NIntent intent in creature.IntentContainer.GetChildren().OfType<NIntent>())
                intent.Modulate = color;

            if (forecast?.NotPreviewed.Count > 0)
                MarkSources(creature, forecast.NotPreviewed);
        }

        added.RemoveAll(n => !GodotObject.IsInstanceValid(n));
        bars.RemoveAll(b => !GodotObject.IsInstanceValid(b.Bar));

        foreach (BarMarks marks in bars)
        {
            marks.Shield.Show(CoverOf(marks.Creature));
            Draw(marks);
        }
    }

    /// <summary>
    ///     Starts to draw on <paramref name="bar"/>, which the game has just given to
    ///     <paramref name="creature"/>.
    /// </summary>
    public static void Add(NHealthBar bar, Creature creature)
    {
        HashSet<Node> before = [.. Children()];

        try
        {
            bars.Add(new BarMarks(bar, creature));
        }
        finally
        {
            added.AddRange(Children().Where(n => !before.Contains(n)));
        }

        IEnumerable<Node> Children()
        {
            return bar.FindChildren("*", owned: false);
        }
    }

    /// <summary>
    ///     Draws the marks on <paramref name="bar"/> again, after the game has set it out.
    /// </summary>
    public static void Refresh(NHealthBar bar)
    {
        if (Layout is null)
            return;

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
    ///     Puts a <c>?</c> on the icon of each of the creature's powers, and of your relics, that
    ///     <paramref name="sources"/> names.
    /// </summary>
    private static void MarkSources(NCreature creature, IReadOnlyList<string> sources)
    {
        foreach (NPower power in creature.GetNode("%HealthBar/%PowerContainer").GetChildren().OfType<NPower>())
        {
            if (sources.Contains(power.Model.Id.ToString()))
                AddBadge(power);
        }

        if (!LocalContext.IsMe(creature.Entity))
            return;

        foreach (NRelicInventoryHolder holder in NRun.Instance!.GlobalUi.RelicInventory.RelicNodes)
        {
            if (sources.Contains(holder.Relic.Model.Id.ToString()))
                AddBadge(holder);
        }
    }

    /// <summary>
    ///     Puts back what <paramref name="layout"/> moved on a bar. The game hides the HP number in the
    ///     co-op list, unless the layout now in use keeps it.
    /// </summary>
    private static void PutBack(BarMarks marks, Layout? layout)
    {
        marks.StopMotion();
        layout?.Restore(marks);
        if (marks.Bar.Owner is NMultiplayerPlayerState)
            marks.Bar.FadeOutHpLabel(0f, 0f);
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
        marks.Draw(ForecastOf(marks.Creature), ForecastOf(marks.Creature, shownBefore));
        // The last fight's bars leave the scene before the game frees them, and have no screen to measure.
        if (!marks.Bar.IsInsideTree())
            return;

        Layout?.Place(marks, bars);
        marks.Shield.Place();
    }

    private static CreatureForecast? ForecastOf(Creature creature)
    {
        return ForecastOf(creature, shown);
    }

    private static CreatureForecast? ForecastOf(
        Creature creature,
        IReadOnlyDictionary<CreatureId, CreatureForecast>? forecasts
    )
    {
        return CreatureMap.TryIdOf(creature) is
            { } id
            ? forecasts?.GetValueOrDefault(id)
            : null;
    }

    /// <summary>
    ///     Measures the creature's block against the enemies' attacks. An enemy's block faces none, so its
    ///     shield stays whole.
    /// </summary>
    private static BlockCover? CoverOf(Creature creature)
    {
        if (ForecastOf(creature) is not
            { } own)
            return null;

        IEnumerable<CreatureForecast> behind = creature.Side == CombatSide.Player
            ? creature.Pets.Select(ForecastOf).OfType<CreatureForecast>().Prepend(own)
            : [];
        return BlockCover.Of(creature.Block, own.Likeliest.BlockArriving, behind);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rooms;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Display;

/// <summary>
///     Draws the last finished forecast on every health bar and intent. While it is off, the game
///     looks as it does without the mod.
/// </summary>
internal static class ForecastDisplay
{
    /// <summary>
    ///     How close to the screen's right edge a line may come.
    /// </summary>
    private const float EDGE = 6f;

    /// <summary>
    ///     How far apart the middle lines of two bars can be when one still stands in the way of the
    ///     other's line.
    /// </summary>
    private const float SAME_ROW = 60f;

    /// <summary>
    ///     The least of a shield that keeps its colours while an attack gets past the block.
    /// </summary>
    private const float LEAST_SHIELD = 0.12f;

    private static readonly Color dimmed = new(1f, 1f, 1f, 0.4f);

    private static readonly string poison = PowerKeys.Of<PoisonPower>();

    /// <summary>
    ///     Every node <see cref="Add"/> put on a bar.
    /// </summary>
    private static readonly List<Node> added = new();

    private static readonly List<Control> badges = new();
    private static readonly List<BarMarks> bars = new();

    private static readonly IReadOnlySet<PowerModel> noPowers = new HashSet<PowerModel>();

    /// <summary>
    ///     The block on each creature's shield, its line if it has one, and the powers that the line says
    ///     everything about. They are worked out once for each forecast.
    /// </summary>
    private static readonly Dictionary<Creature, (int Block, LineText? Line, IReadOnlySet<PowerModel> Said)> texts
        = new();

    /// <summary>
    ///     The identifier of the card that <see cref="shown"/> is after, or <see langword="null"/> for the
    ///     round as it stands.
    /// </summary>
    private static string? card;

    private static ForecastResult? shown;

    /// <summary>
    ///     The round without the hovered card, or <see langword="null"/> when none is hovered.
    /// </summary>
    private static ForecastResult? shownBefore;

    /// <summary>Whether the mod draws anything.</summary>
    public static bool IsOn { get; private set; } = true;

    /// <summary>
    ///     Why the hovered card has no preview, or <see langword="null"/> when it has one, when it can't
    ///     be played as it is aimed, and when no card is hovered. Without it, a refused card looks like
    ///     one that changes nothing.
    /// </summary>
    public static Refusal? Refused { get; private set; }

    /// <summary>
    ///     Switches between the plain game and the forecast.
    /// </summary>
    public static void Toggle()
    {
        Show(null);
        IsOn = !IsOn;
        foreach (BarMarks marks in bars)
            PutBack(marks);

        WriteIntents();
        ForecastFeed.Restart();
        Log.Info($"[VanillaPlusUI] Switched {(IsOn ? "on" : "off")} by key.");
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

        IsOn = true;
        WriteIntents();
        ForecastFeed.Restart();
    }

    /// <summary>
    ///     Takes the mod off every bar. A step that fails doesn't stop the rest.
    /// </summary>
    public static void Remove()
    {
        IsOn = false;
        ModEntry.Failsafe.Attempt(() => Show(null));
        foreach (BarMarks marks in bars.Where(b => GodotObject.IsInstanceValid(b.Bar)))
            ModEntry.Failsafe.Attempt(() => PutBack(marks));

        ModEntry.Failsafe.Attempt(WriteIntents);
        foreach (Node node in added.Where(GodotObject.IsInstanceValid))
            node.QueueFree();

        bars.Clear();
        added.Clear();
    }

    /// <summary>
    ///     Shows <paramref name="forecast"/>, or clears the marks when it is <see langword="null"/>. For a
    ///     hovered card, <paramref name="forecast"/> is the round after the card that
    ///     <paramref name="cardId"/> names, <paramref name="withoutCard"/> is the round before it, and
    ///     every number takes the colour of what the card does to it. The next call without them lets go
    ///     of the card. <paramref name="refused"/> says why a hovered card has no forecast of its own.
    /// </summary>
    public static void Show(
        ForecastResult? forecast,
        ForecastResult? withoutCard = null,
        string? cardId = null,
        Refusal? refused = null
    )
    {
        Refused = refused;
        shown = forecast;
        shownBefore = withoutCard;
        card = cardId;

        foreach (Control badge in badges.Where(GodotObject.IsInstanceValid))
            badge.QueueFree();

        badges.Clear();
        added.RemoveAll(n => !GodotObject.IsInstanceValid(n));
        bars.RemoveAll(b => !GodotObject.IsInstanceValid(b.Bar));

        foreach (NCreature creature in NCombatRoom.Instance?.CreatureNodes ?? [])
        {
            CreatureForecast? own = ForecastOf(creature.Entity);
            foreach (NIntent intent in IntentsOf(creature))
                Mark(intent, own);

            if (own?.NotPreviewed.Count > 0)
                MarkSources(creature, own.NotPreviewed);
        }

        if (refused is not null)
            MarkCard();

        texts.Clear();

        foreach (Creature creature in bars.Select(b => b.Creature).Distinct())
        {
            Sum? sum = SumOf(creature, shown, card);
            // The rows don't move for a hovered card, so the round without it decides.
            Sum? settled = shownBefore is null ? sum : SumOf(creature, shownBefore, null);
            IReadOnlySet<PowerModel> said = settled?.Loss > 0
                ? PowerRows.SaidBy(settled.Terms, creature.Powers.Where(p => p.IsVisible))
                : noPowers;
            LineText? line = sum?.Loss > 0 ? TextOf(creature, sum) : TextWithoutLoss(creature, said);
            texts[creature] = (sum?.Block ?? creature.Block, line, said);
        }

        foreach (BarMarks marks in bars)
            Draw(marks);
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
        // The game can free the last fight's bars after it has set up the next fight's.
        bars.RemoveAll(b => !GodotObject.IsInstanceValid(b.Bar));

        foreach (BarMarks marks in bars)
        {
            if (marks.Bar == bar)
                Draw(marks);
        }
    }

    /// <summary>
    ///     Sets out the power icons in <paramref name="container"/> again, after the game has.
    /// </summary>
    public static void Arrange(NPowerContainer container)
    {
        if (!IsOn)
            return;

        foreach (BarMarks marks in bars)
            marks.Arrange(container);
    }

    /// <summary>
    ///     Follows the game as it fades the power icons of <paramref name="display"/>, or brings them
    ///     back.
    /// </summary>
    public static void FadeRows(NCreatureStateDisplay display, bool faded)
    {
        foreach (BarMarks marks in bars.Where(b => GodotObject.IsInstanceValid(b.Bar) && b.Bar.Owner == display))
            marks.FadeRows(faded);
    }

    /// <summary>
    ///     Adds the whole damage of an attack with several hits to its intent, as in <c>12x2 (24)</c>.
    /// </summary>
    public static void AddTotal(
        MegaRichTextLabel label,
        AbstractIntent intent,
        IEnumerable<Creature> targets,
        Creature owner
    )
    {
        if (IsOn
            && intent is AttackIntent
            {
                Repeats: > 1,
            } attack)
            label.Text += $" ({attack.GetTotalDamage(targets, owner)})";
    }

    /// <summary>
    ///     Has the game write every intent on screen again.
    /// </summary>
    private static void WriteIntents()
    {
        foreach (NIntent intent in NCombatRoom.Instance?.CreatureNodes.SelectMany(IntentsOf) ?? [])
            intent.Call("UpdateVisuals");
    }

    private static IEnumerable<NIntent> IntentsOf(NCreature creature)
    {
        return creature.IntentContainer.GetChildren().OfType<NIntent>();
    }

    /// <summary>
    ///     Dims an intent that never happens, and puts two question marks on one that may not.
    /// </summary>
    private static void Mark(NIntent intent, CreatureForecast? forecast)
    {
        const int FONT = 22;

        intent.Modulate = forecast?.NeverActs == true ? dimmed : Colors.White;
        if (forecast is null or
            {
                NeverActs: true,
            } or
            {
                DeathBeforeActingChance: <= 0d,
            })
            return;

        // The marks bob up and down with the intent.
        Control holder = intent.GetNode<Control>("%IntentHolder");
        MegaLabel? like = bars.FirstOrDefault()?.HpLabel;
        if (like is null)
            return;

        for (int i = 0; i < 2; i++)
        {
            MegaLabel mark = Digits.AddMark(holder, like, FONT, i == 1);
            Digits.Place(mark, 38f + (i * Digits.WidthOf(mark, "?", FONT)), 52f, FONT);
            badges.Add(mark);
        }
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
    ///     Puts a <c>?</c> on the upper right corner of the hovered card, which has no forecast. It goes on
    ///     the card's holder, because the game uses the card's own node again for another card.
    /// </summary>
    private static void MarkCard()
    {
        const int FONT = 48;

        if (ForecastFeed.Previewed is not
                { } hovered
            || NPlayerHand.Instance?.GetCardHolder(hovered) is not
                { } holder
            || bars.FirstOrDefault()?.HpLabel is not
                { } like)
            return;

        MegaLabel mark = Digits.AddMark(holder, like, FONT);
        Digits.Place(mark, 128f, -192f, FONT);
        badges.Add(mark);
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

    /// <summary>
    ///     Puts back what the mod moved on a bar. The game hides the HP number in the co-op list, unless
    ///     the mod is on and keeps it.
    /// </summary>
    private static void PutBack(BarMarks marks)
    {
        marks.PutBack();
        if (marks.Listed)
            marks.Bar.FadeOutHpLabel(0f, 0f);
    }

    private static void Draw(BarMarks marks)
    {
        // The last fight's bars leave the scene before the game frees them, and have no screen to measure.
        if (!IsOn || !marks.Bar.IsInsideTree())
            return;

        Creature creature = marks.Creature;
        marks.Draw(ForecastOf(creature), ForecastOf(creature, shownBefore));

        (int block, LineText? line, IReadOnlySet<PowerModel> said) = texts.GetValueOrDefault(
            creature,
            (creature.Block, null, noPowers)
        );
        marks.Place(
            HasLine(marks) && marks.Forecast is not null ? line : null,
            said,
            block,
            block != creature.Block,
            HoldOf(creature),
            RoomFor(marks)
        );
    }

    /// <summary>
    ///     Writes the line of <paramref name="creature"/>, which loses HP or may lose it.
    /// </summary>
    private static LineText TextOf(Creature creature, Sum sum)
    {
        CreatureForecast forecast = ForecastOf(creature)!;
        Sum? before = shownBefore is null ? null : SumOf(creature, shownBefore, null) ?? Sum.Nothing;
        int stopped = StoppedBy(creature);
        List<Term> terms = [.. sum.Terms];
        if (stopped > 0)
            terms.Add(new Term(HpLoss.ATTACK, -stopped) { Stopped = true });

        // The dimmed term already says what the card does to the attacks, unless it does more.
        bool sameAttacks = stopped > 0 && sum.Attacks - stopped == before!.Attacks;

        float max = creature.MaxHp;
        bool inDoubt = !forecast.Likeliest.Certain || forecast.NotPreviewed.Count > 0 || sum.Terms.Any(t => t.InDoubt);
        return new LineText(
            terms
                .Select(t => (t,
                    before is null || t.Stopped || (sameAttacks && t.IsAttack)
                        ? Change.None
                        : ChangeFrom(t.Amount - before.AmountOf(t)))
                )
                .ToList(),
            sum.Loss,
            before is null ? Change.None : ChangeFrom(before.Loss - sum.Loss),
            inDoubt,
            new HeartState(
                creature.CurrentHp / max,
                forecast.WorstHp / max,
                forecast.BestHp / max,
                sum.PoisonLoss / max
            )
        );

        // More block and less damage is good for you, and bad for you on an enemy.
        Change ChangeFrom(int gain)
        {
            return (creature.Side == CombatSide.Player ? gain : -gain) switch
            {
                > 0 => Change.Better,
                < 0 => Change.Worse,
                _ => Change.None,
            };
        }
    }

    /// <summary>
    ///     Writes the line of <paramref name="creature"/>, which loses nothing. While a hovered card stops
    ///     all the damage, the block of the powers in <paramref name="said"/> keeps its place on the line,
    ///     as far as it still comes. An effect that the forecast can't tell leaves a question mark.
    /// </summary>
    private static LineText? TextWithoutLoss(Creature creature, IReadOnlySet<PowerModel> said)
    {
        IReadOnlyList<ReceiptLine> lines = CreatureMap.TryIdOf(creature) is
            { } id
            ? shown?.Worst.GetValueOrDefault(id)?.Lines ?? []
            : [];
        List<(Term, Change)> terms = said
            .Select(p => new Term(
                    PowerKeys.Of(p),
                    lines
                        .Where(l => l.Source == PowerKeys.Of(p) && l.Event == ReceiptEvent.BlockGained)
                        .Sum(l => l.BlockChange)
                )
            )
            .Where(t => t.Amount > 0)
            .Select(t => (t, Change.None))
            .ToList();
        bool inDoubt = ForecastOf(creature)?.NotPreviewed.Count > 0;
        return terms.Count > 0 || inDoubt ? new LineText(terms, 0, Change.None, inDoubt, default(HeartState)) : null;
    }

    /// <summary>
    ///     Adds up the worst way the round of <paramref name="result"/> can go for
    ///     <paramref name="creature"/>, or returns <see langword="null"/> when it loses nothing and gains
    ///     no block. Without a receipt, it gives the loss alone.
    /// </summary>
    private static Sum? SumOf(Creature creature, ForecastResult? result, string? cardId)
    {
        if (ForecastOf(creature, result) is not
                { } forecast
            || CreatureMap.TryIdOf(creature) is not
                { } id)
            return null;

        if (result!.Worst.GetValueOrDefault(id) is
            { } worst)
            return Sum.Of(worst, cardId, poison, Art.StandsApart);

        int loss = forecast.Outcomes.Max(o => o.Loss);
        return loss > 0 ? new Sum(creature.Block, [], loss, 0) : null;
    }

    /// <summary>
    ///     Returns the attack damage that the hovered card spares <paramref name="creature"/> by killing
    ///     enemies before they act.
    /// </summary>
    private static int StoppedBy(Creature creature)
    {
        if (shownBefore is null
            || CreatureMap.TryIdOf(creature) is not
                { } id
            || shownBefore.Worst.GetValueOrDefault(id) is not
                { } worst)
            return 0;

        return Sum.AttacksBy(
            worst,
            dealer => shown?.Creatures.GetValueOrDefault(dealer)?.NeverActs == true
                && shownBefore.Creatures.GetValueOrDefault(dealer)?.NeverActs == false
        );
    }

    /// <summary>
    ///     Returns the share of the creature's shield that keeps its colours: how far its block goes
    ///     against the attacks. An enemy's block faces none, so its shield stays whole.
    /// </summary>
    private static float HoldOf(Creature creature)
    {
        if (creature.Side == CombatSide.Enemy
            || ForecastOf(creature) is not
                { } own)
            return 1f;

        BlockCover cover = BlockCover.Of(
            creature.Block,
            own.Likeliest.BlockArriving,
            creature.Pets.Select(p => ForecastOf(p)).OfType<CreatureForecast>().Prepend(own)
        );
        return Math.Max(LEAST_SHIELD, cover.Level);
    }

    private static CreatureForecast? ForecastOf(Creature creature)
    {
        return ForecastOf(creature, shown);
    }

    private static CreatureForecast? ForecastOf(Creature creature, ForecastResult? result)
    {
        return CreatureMap.TryIdOf(creature) is
            { } id
            ? result?.Creatures.GetValueOrDefault(id)
            : null;
    }

    /// <summary>
    ///     Whether the bar gets a line. The other players stand close together beside you, so their lines
    ///     are in the co-op list, and yours is beside you.
    /// </summary>
    private static bool HasLine(BarMarks marks)
    {
        Creature creature = marks.Creature;
        if (marks.Listed)
            return !LocalContext.IsMe(creature);

        return creature.Side == CombatSide.Enemy || LocalContext.IsMe(creature) || LocalContext.IsMe(creature.PetOwner);
    }

    /// <summary>
    ///     Returns how far past the bar's right end a line can reach before it comes too close to the next
    ///     creature's bar, or to the edge of the screen.
    /// </summary>
    private static float RoomFor(BarMarks marks)
    {
        Rect2 bar = AreaOf(marks);
        float scale = marks.Bar.HpBarContainer.GetGlobalTransformWithCanvas().Scale.X;
        float edge = marks.Bar.GetViewportRect().Size.X - EDGE;

        if (!marks.Listed)
        {
            foreach (BarMarks other in bars)
            {
                if (other == marks || other.Listed || !other.Creature.IsAlive || !other.Bar.IsInsideTree())
                    continue;

                Rect2 next = AreaOf(other);
                if (next.Position.X > bar.Position.X && Math.Abs(next.Position.Y - bar.Position.Y) < SAME_ROW)
                    edge = Math.Min(edge, next.Position.X - (LineLayout.CLEARANCE * scale));
            }
        }

        return (edge - bar.End.X) / scale;
    }

    private static Rect2 AreaOf(BarMarks marks)
    {
        Control bar = marks.Bar.HpBarContainer;
        return bar.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, bar.Size);
    }
}

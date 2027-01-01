using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rooms;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Display;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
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

    private static readonly Color dimmed = new(1f, 1f, 1f, 0.4f);

    private static readonly string doom = PowerKeys.Of<DoomPower>();

    private static readonly string poison = PowerKeys.Of<PoisonPower>();

    /// <summary>
    ///     Every node <see cref="Add"/> put on a bar.
    /// </summary>
    private static readonly List<Node> added = new();

    private static readonly List<BarMarks> bars = new();

    /// <summary>
    ///     The Block that would save each player who dies in <see cref="shown"/>, as far as it is known.
    /// </summary>
    private static IReadOnlyDictionary<CreatureId, (int Block, int Hp)> blockToLive
        = ReadOnlyDictionary<CreatureId, (int Block, int Hp)>.Empty;

    /// <summary>
    ///     The block on each creature's shield, and its line if it has one. They are worked out once for
    ///     each forecast.
    /// </summary>
    private static readonly Dictionary<Creature, (ShieldBlock Block, LineText? Line)> texts = new();

    /// <summary>
    ///     The question marks on intents, icons, and cards, by the node each marks and its number there.
    /// </summary>
    private static readonly Dictionary<(Control Node, int Index), Control> badges = new();

    /// <summary>
    ///     The question marks of the last forecast, which the next one takes over as far as it has the
    ///     same.
    /// </summary>
    private static readonly Dictionary<(Control Node, int Index), Control> lastBadges = new();

    /// <summary>
    ///     The identifier of the card that <see cref="shown"/> is after, or <see langword="null"/> for the
    ///     round as it stands.
    /// </summary>
    private static string? card;

    /// <summary>
    ///     The End Turn button of the fight on screen, and the mark above it.
    /// </summary>
    private static (NEndTurnButton Button, EndTurnMark Mark)? endTurn;

    /// <summary>
    ///     The bar whose creature the player points at, and whether the game's own tooltips for the
    ///     creature stay beside the forecast's. They do for a controller, which can't point at the powers.
    /// </summary>
    private static (BarMarks Marks, bool KeepsGameTips)? pointed;

    /// <summary>
    ///     The hits of the hovered card that each pick one of several enemies at random, if it has any.
    /// </summary>
    private static RandomHits? random;

    private static ForecastResult? shown;

    /// <summary>
    ///     The round without the hovered card, or <see langword="null"/> when none is hovered.
    /// </summary>
    private static ForecastResult? shownBefore;

    private static ForecastTip? tip;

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
        Log.Info($"[VanillaPlusUI] Switched {(IsOn ? "on" : "off")}.");
    }

    /// <summary>
    ///     Leaves the forecast off as the game starts, before there is anything to draw on.
    /// </summary>
    public static void StartOff()
    {
        IsOn = false;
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
        pointed = null;
        ModEntry.Failsafe.Attempt(ShowTip);
        ModEntry.Failsafe.Attempt(() => Show(null));
        foreach (BarMarks marks in bars.Where(b => GodotObject.IsInstanceValid(b.Bar)))
            ModEntry.Failsafe.Attempt(() => PutBack(marks));

        ModEntry.Failsafe.Attempt(WriteIntents);
        foreach (Node node in added.Where(GodotObject.IsInstanceValid))
            node.QueueFree();

        bars.Clear();
        added.Clear();
        endTurn = null;
    }

    /// <summary>
    ///     Shows <paramref name="forecast"/>, or clears the marks when it is <see langword="null"/>. For a
    ///     hovered card, <paramref name="forecast"/> is the round after the card that
    ///     <paramref name="cardId"/> names, <paramref name="withoutCard"/> is the round before it, and
    ///     every number takes the colour of what the card does to it. The next call without them lets go
    ///     of the card. <paramref name="refused"/> says why a hovered card has no forecast of its own.
    ///     With <paramref name="randomHits"/>, the card says what they do in all, and each enemy has the
    ///     odds of what they do to it.
    /// </summary>
    public static void Show(
        ForecastResult? forecast,
        ForecastResult? withoutCard = null,
        string? cardId = null,
        Refusal? refused = null,
        RandomHits? randomHits = null
    )
    {
        Refused = refused;
        shown = forecast;
        shownBefore = withoutCard;
        card = cardId;
        random = randomHits;
        blockToLive = ReadOnlyDictionary<CreatureId, (int Block, int Hp)>.Empty;

        foreach (((Control, int) place, Control badge) in badges)
            lastBadges[place] = badge;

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
            MarkCard("?", 48, 128f, -192f);
        else if (random?.Text is
            { } total)
            MarkCard(total, 30, null, 156f);

        foreach (Control badge in lastBadges.Values.Where(GodotObject.IsInstanceValid))
            badge.QueueFree();

        lastBadges.Clear();
        texts.Clear();

        foreach (Creature creature in bars.Select(b => b.Creature).Distinct())
        {
            RoundEnd? end = EndOf(creature, shown, card);
            int had = ReceiptOf(creature, shown)?.Block ?? creature.Block;
            texts[creature] = (new ShieldBlock(end?.Block ?? had, had) { Left = end?.BlockLeft },
                end is null ? null : LineOf(creature, end, EndOf(creature, shownBefore, null)));
        }

        foreach (BarMarks marks in bars)
            Draw(marks);

        // The first forecast is the one that a fight makes while its room loads.
        if (tip?.IsCurrent != true
            && bars.Select(TipOf).OfType<TipText>().FirstOrDefault() is
                { } text)
            MakeTip(text);

        ShowTip();
    }

    /// <summary>
    ///     Adds <paramref name="found"/> to the tooltips of the players who die in the forecast on show.
    ///     That has the Block that would save each one, and the HP that they would end on.
    /// </summary>
    public static void ShowBlockToLive(IReadOnlyDictionary<CreatureId, (int Block, int Hp)> found)
    {
        blockToLive = found;
        ShowTip();
    }

    /// <summary>
    ///     Opens the tooltip of the creature whose bar is <paramref name="bar"/>, until
    ///     <see cref="Leave"/>. The game's own tooltips for the creature close, unless
    ///     <paramref name="keepsGameTips"/> is set. Like the game's, it doesn't open while you aim.
    /// </summary>
    public static void Point(NHealthBar bar, bool keepsGameTips = false)
    {
        if (NTargetManager.Instance.IsInSelection)
            return;

        pointed = bars.Find(b => b.Bar == bar) is
            { } marks
            ? (marks, keepsGameTips)
            : null;
        ShowTip();
    }

    /// <summary>
    ///     Closes the tooltip of the creature whose bar is <paramref name="bar"/>.
    /// </summary>
    public static void Leave(NHealthBar bar)
    {
        if (pointed?.Marks.Bar != bar)
            return;

        pointed = null;
        ShowTip();
    }

    /// <summary>
    ///     Keeps the tooltip and the game's own for <paramref name="creature"/> clear of each other.
    /// </summary>
    public static void MakeRoom(NCreature creature)
    {
        tip?.MakeRoom(creature.Hitbox);
    }

    /// <summary>
    ///     Starts to draw on <paramref name="bar"/>, which the game has just given to
    ///     <paramref name="creature"/>, unless the marks don't <see cref="BarMarks.Fit"/> it.
    /// </summary>
    public static void Add(NHealthBar bar, Creature creature)
    {
        if (!BarMarks.Fit(bar))
            return;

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
    ///     Draws every bar's marks and the open tooltip again, in the room that the window now has.
    /// </summary>
    public static void RefreshAll()
    {
        foreach (BarMarks marks in bars.Where(b => GodotObject.IsInstanceValid(b.Bar)))
            Draw(marks);

        ShowTip();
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
    ///     Follows the game as it fades the power icons under <paramref name="bar"/>, or brings them back.
    /// </summary>
    public static void FadeRows(NHealthBar bar, bool faded)
    {
        bars.Find(b => b.Bar == bar)?.FadeRows(faded);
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
            int index = i;
            AddBadge(
                intent,
                index,
                () =>
                {
                    MegaLabel mark = Digits.AddMark(holder, like, FONT, index == 1);
                    Digits.Place(mark, 38f + (index * Digits.WidthOf(mark, "?", FONT)), 52f, FONT);
                    return mark;
                }
            );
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
                MarkIcon(power);
        }

        if (!LocalContext.IsMe(creature.Entity))
            return;

        foreach (NRelicInventoryHolder holder in NRun.Instance!.GlobalUi.RelicInventory.RelicNodes)
        {
            if (sources.Contains(holder.Relic.Model.Id.ToString()))
                MarkIcon(holder);
        }
    }

    /// <summary>
    ///     Writes <paramref name="text"/> on the hovered card: a <c>?</c> on the upper right corner of one
    ///     with no forecast, or what its random hits do in all. Its middle is <paramref name="down"/>
    ///     below the card's. It starts at <paramref name="left"/>, or is in the middle of the card when
    ///     that is <see langword="null"/>. It goes on the card's holder, because the game uses the card's
    ///     own node again for another card.
    /// </summary>
    private static void MarkCard(string text, int font, float? left, float down)
    {
        if (ForecastFeed.Previewed is not
            { } hovered)
            return;

        if (NPlayerHand.Instance?.GetCardHolder(hovered) is not
            { } holder)
        {
            ForecastLog.MissesMark(hovered, "the hand has no holder for the card");
            return;
        }

        if (bars.FirstOrDefault()?.HpLabel is not
            { } like)
        {
            ForecastLog.MissesMark(hovered, "no health bar is there to copy the text from");
            return;
        }

        // Each of the two is a node of its own, because only the question mark bobs.
        MegaLabel mark = (MegaLabel)AddBadge(
            holder,
            left is null ? 1 : 0,
            () => left is null ? Digits.Add(holder, like, font) : Digits.AddMark(holder, like, font)
        );
        mark.Text = text;
        Digits.Place(mark, left ?? (-Digits.WidthOf(mark, text, font) / 2f), down, font);
        if (left is not null)
            ForecastLog.FollowsMark(hovered, mark);
    }

    private static void MarkIcon(Control icon)
    {
        Control badge = AddBadge(
            icon,
            0,
            () =>
            {
                TextureRect mark = new()
                {
                    Texture = Art.Unknown,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                };
                icon.AddChild(mark);
                return mark;
            }
        );
        // The icons of powers change size when the mod is switched on.
        badge.Size = icon.Size * 0.75f;
        badge.Position = icon.Size * new Vector2(0.5f, -0.2f);
    }

    /// <summary>
    ///     Keeps the question mark that <paramref name="node"/> had in the last forecast, or adds one with
    ///     <paramref name="make"/>.
    /// </summary>
    private static Control AddBadge(Control node, int index, Func<Control> make)
    {
        bool isKept = lastBadges.Remove((node, index), out Control? badge) && GodotObject.IsInstanceValid(badge);
        return badges[(node, index)] = isKept ? badge! : make();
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
        marks.Draw(WithoutUnlikely(creature, ForecastOf(creature)), ForecastOf(creature, shownBefore));

        (ShieldBlock block, LineText? line) = texts.GetValueOrDefault(creature);
        block = block.After(creature.Block);
        texts[creature] = (block, line);
        LineText? told = marks.Forecast is not null ? line : null;
        marks.Place(
            HasLine(marks) ? told : null,
            block.Shown,
            block.FromCard,
            block.Share,
            RoomFor(marks)
        );

        if (LocalContext.IsMe(creature))
            DrawOnEndTurn(marks.HpLabel, told);
    }

    /// <summary>
    ///     Draws the HP of <paramref name="line"/> above the End Turn button too, in the font of
    ///     <paramref name="like"/>.
    /// </summary>
    private static void DrawOnEndTurn(MegaLabel like, LineText? line)
    {
        if (NCombatRoom.Instance?.Ui.EndTurnButton is not
            { } button)
            return;

        if (endTurn?.Button != button)
        {
            endTurn = (button, new EndTurnMark(button, like));
            added.Add(endTurn.Value.Mark.Root);
        }

        endTurn.Value.Mark.Show(line);
    }

    /// <summary>
    ///     Makes the tooltip and writes <paramref name="text"/> in it once, so that its code is compiled
    ///     before anyone points at a bar.
    /// </summary>
    private static void MakeTip(TipText text)
    {
        tip?.Free();
        tip = new ForecastTip();
        tip.Show(text, Change.None, _ => Vector2.Zero);
    }

    private static void ShowTip()
    {
        (BarMarks? marks, bool keepsGameTips) = pointed.GetValueOrDefault();
        TipText? text = marks is not null && GodotObject.IsInstanceValid(marks.Bar) ? TipOf(marks) : null;

        if (text is null)
        {
            tip?.Show(null, Change.None, _ => Vector2.Zero);
            return;
        }

        // A creature can get its first text between two forecasts, as when it comes back to life.
        tip ??= new ForecastTip();
        int? before = ForecastOf(marks!.Creature, shownBefore)?.WorstHp;
        tip.Show(text, ChangeFor(marks.Creature, text.Worst - (before ?? text.Worst)), size => PlaceTip(marks, size));
        if (NCombatRoom.Instance?.GetCreatureNode(marks.Creature) is not
            { } creature)
            return;

        if (keepsGameTips)
            MakeRoom(creature);
        else
            creature.HideHoverTips();
    }

    private static TipText? TipOf(BarMarks marks)
    {
        if (marks.Forecast is null
            || ForecastOf(marks.Creature) is not
                { } forecast)
            return null;

        CreatureId id = CreatureMap.IdOf(marks.Creature);
        DoomAhead ahead = DoomAhead.Of(shown!, id, doom);
        TipText? text = TipText.Of(
            forecast,
            WorstOf(marks.Creature, shown) ?? TipText.WithoutLoss(shown!.Receipts.GetValueOrDefault(id)),
            marks.Creature.CurrentHp,
            card is null ? null : (card, Art.NameOf(card)),
            (doom, ahead),
            TipPhrases.In(LocManager.Instance.Language)
        );
        return text is not null && blockToLive.TryGetValue(id, out (int, int) toLive)
            ? text with { ToLive = toLive }
            : text;
    }

    /// <summary>
    ///     Returns the corner of a tooltip of <paramref name="size"/>: above the line, past the bar's end,
    ///     and on the screen. The co-op list is at the top of the screen, so there it goes past the line.
    /// </summary>
    private static Vector2 PlaceTip(BarMarks marks, Vector2 size)
    {
        const float PAST_BAR = 5.5f;
        const float ABOVE_BAR = 41f;
        const float CLEAR = 4f;

        Rect2 bar = AreaOf(marks);
        Rect2 line = marks.LineArea;
        line = new Rect2(new Vector2(bar.End.X, bar.GetCenter().Y) + line.Position, line.Size);
        Vector2 corner = marks.Listed
            ? new Vector2(line.End.X + PAST_BAR, bar.Position.Y - ABOVE_BAR)
            : new Vector2(bar.End.X + PAST_BAR, Math.Min(bar.Position.Y - ABOVE_BAR, line.Position.Y - CLEAR) - size.Y);
        Vector2 room = marks.Bar.GetViewportRect().Size - size - new Vector2(EDGE, EDGE);
        return corner.Clamp(Vector2.Zero, room);
    }

    /// <summary>
    ///     Writes the line of <paramref name="creature"/> from <paramref name="end"/>, or returns
    ///     <see langword="null"/> when there is nothing to tell. Players always have a line, pets when
    ///     something happens to them, and enemies when their HP changes. While a card is hovered,
    ///     <paramref name="before"/> is the end without it. It decides which power icons lie on the line,
    ///     so that they don't move for the card. A card that saves HP colours the shield's number when no
    ///     heart is there to say so.
    /// </summary>
    internal static LineText? LineOf(Creature creature, RoundEnd end, RoundEnd? before)
    {
        CreatureForecast forecast = ForecastOf(creature)!;
        bool isUnread = forecast.NotPreviewed.Count > 0;
        IReadOnlyList<Term> stopped = StoppedBy(creature);
        bool isTold = creature.IsPlayer || isUnread || stopped.Count > 0 || WorstOf(creature, shown) is not null;
        if (end.Loss == 0 && (end.BlockLeft is null || !isTold))
            return null;

        float max = creature.MaxHp;
        bool showsBlock = ShowsBlock(creature, shown, end);
        Sum sum = SumOf(creature, shown, card, showsBlock);
        Sum? sumBefore = before is null
            ? null
            : SumOf(creature, shownBefore, null, ShowsBlock(creature, shownBefore, before));
        List<(Term Term, Change Change)> terms = TermsOf(creature, sum, sumBefore, stopped);
        LineText line = new(
            terms,
            end.Loss,
            showsBlock ? end.BlockLeft : null,
            isUnread || end.InDoubt || !forecast.Likeliest.Certain,
            new HeartState(
                creature.CurrentHp / max,
                forecast.WorstHp / max,
                forecast.BestHp / max,
                end.PoisonLoss / max
            )
        )
        {
            HpLeft = forecast.WorstHp,
            Totals = TotalsOf(creature, terms, sum, sumBefore),
            Said = PowerRows.SaidBy((sumBefore ?? sum).Terms, creature.Powers.Where(p => p.IsVisible)),
        };
        if (IsLeftToChance(creature))
            return WithOdds(line, forecast, max);

        if (before is null)
            return line;

        int saved = before.Loss - end.Loss;
        int blockGain = end.Loss == 0 && saved != 0 ? saved : (end.BlockLeft - before.BlockLeft) ?? 0;
        return line with { HpChange = ChangeFor(creature, saved), BlockChange = ChangeFor(creature, blockGain) };
    }

    /// <summary>
    ///     Whether the line of <paramref name="creature"/> has the block left. A death doesn't show it, and
    ///     neither does a loss with no block left. An enemy has none to tell.
    /// </summary>
    private static bool ShowsBlock(Creature creature, ForecastResult? result, RoundEnd end)
    {
        return end.BlockLeft is not null
            && ForecastOf(creature, result)!.WorstHp > 0
            && (end.Loss <= 0 || end.BlockLeft > 0);
    }

    /// <summary>
    ///     Returns the terms of <paramref name="sum"/> and the attacks in <paramref name="stopped"/>, each
    ///     with what the hovered card does to it. <paramref name="before"/> is the sum without the card.
    ///     The card's random hits aren't there, because the line ends in what they are likely to do.
    /// </summary>
    private static List<(Term, Change)> TermsOf(Creature creature, Sum sum, Sum? before, IReadOnlyList<Term> stopped)
    {
        if (IsLeftToChance(creature))
            return sum.Terms.Where(t => t.Source != card).Select(t => (t, Change.None)).ToList();

        // The dimmed term already says what the card does to the attacks, unless it does more.
        bool sameAttacks = stopped.Count > 0 && sum.Attacks + stopped[0].Amount == before!.Attacks;
        return sum
            .Terms.Concat(stopped)
            .Select(t => (t with { ShowsCard = creature.Side == CombatSide.Player },
                before is null || t.Stopped || (sameAttacks && t.IsAttack)
                    ? Change.None
                    : ChangeFor(creature, sum.GainOver(before, t)))
            )
            .ToList();
    }

    /// <summary>
    ///     Returns the totals of <paramref name="terms"/>, each with what the hovered card does to its
    ///     causes. An attack that the card stops is missing from the total of the damage, whose colour
    ///     tells of it. Without that total, the dimmed attack stays.
    /// </summary>
    private static List<(Term, Change)> TotalsOf(
        Creature creature,
        List<(Term Term, Change Change)> terms,
        Sum sum,
        Sum? before
    )
    {
        List<(Term Term, Change Change)> totals = Sum
            .TotalsOf(terms.Select(t => t.Term).Where(t => !t.Stopped))
            .Select(t => t.IsTotal ? (t, ChangeOf(t.Kind)) : terms.Find(own => own.Term == t))
            .ToList();
        if (!totals.Exists(t => t.Term is { IsTotal: true, Kind: TermKind.Damage }))
            totals.AddRange(terms.Where(t => t.Term.Stopped));

        return totals;

        Change ChangeOf(TermKind kind)
        {
            return before is null || IsLeftToChance(creature)
                ? Change.None
                : ChangeFor(creature, sum.GainOver(before, kind));
        }
    }

    /// <summary>
    ///     Adds up what the worst way the round of <paramref name="result"/> can go does to
    ///     <paramref name="creature"/>, whose line has the block left if it <paramref name="endsInBlock"/>.
    /// </summary>
    private static Sum SumOf(Creature creature, ForecastResult? result, string? cardId, bool endsInBlock)
    {
        return ReceiptOf(creature, result) is
            { } worst
            ? Sum.Of(worst, cardId, endsInBlock, Art.StandsApart)
            : Sum.Nothing;
    }

    /// <summary>
    ///     Returns the attacks that the hovered card spares <paramref name="creature"/> by killing enemies
    ///     before they act, as one term, or nothing when there are none.
    /// </summary>
    private static IReadOnlyList<Term> StoppedBy(Creature creature)
    {
        if (WorstOf(creature, shownBefore) is not
            { } worst)
            return [];

        int damage = Sum.AttacksBy(
            worst,
            dealer => shown?.Creatures.GetValueOrDefault(dealer)?.NeverActs == true
                && shownBefore!.Creatures.GetValueOrDefault(dealer)?.NeverActs == false
        );
        return damage > 0 ? [new Term(HpLoss.ATTACK, -damage) { Stopped = true }] : [];
    }

    /// <summary>
    ///     Returns <paramref name="line"/> with what the hovered card's random hits are likely to do: the
    ///     chance that the creature dies, or the HP that it is likely to lose. A likely outcome that is a
    ///     gain leaves the line as it is, because a range can't show it.
    /// </summary>
    private static LineText WithOdds(LineText line, CreatureForecast forecast, float max)
    {
        if (MayDie(forecast))
            return line with { Odds = forecast.Death!.Odds, InDoubt = forecast.NotPreviewed.Count > 0 };

        if (MayGain(forecast))
            return line;

        IReadOnlyList<HpOutcome> likely = forecast.Likely;
        return line with
        {
            Odds = $"{likely.Min(o => o.Loss)}\u2013{likely.Max(o => o.Loss)}",
            InDoubt = true,
            Heart = line.Heart with { Worst = likely.Min(o => o.Hp) / max },
        };
    }

    /// <summary>
    ///     Whether the hovered card's random hits decide what <paramref name="creature"/> ends on.
    /// </summary>
    private static bool IsLeftToChance(Creature creature)
    {
        return random is not null && creature.Side == CombatSide.Enemy && ForecastOf(creature)?.Outcomes.Count > 1;
    }

    /// <summary>
    ///     Whether a creature that random hits may kill has the chance of it on its line. One below 1%
    ///     says less than what is likely, unless there is little else to tell.
    /// </summary>
    private static bool MayDie(CreatureForecast forecast)
    {
        return forecast.Death is
            { } death
            && (death.Chance >= 0.01d || forecast.Likely.Contains(death));
    }

    /// <summary>
    ///     Whether a likely outcome of random hits leaves a creature with more HP than it has now.
    /// </summary>
    private static bool MayGain(CreatureForecast forecast)
    {
        return forecast.Likely.Any(o => o.Loss < 0);
    }

    /// <summary>
    ///     Returns <paramref name="forecast"/> for the bar of <paramref name="creature"/>, without what
    ///     random hits are unlikely to do past the range on its line.
    /// </summary>
    private static CreatureForecast? WithoutUnlikely(Creature creature, CreatureForecast? forecast)
    {
        if (forecast is null || !IsLeftToChance(creature) || MayDie(forecast) || MayGain(forecast))
            return forecast;

        int least = forecast.Likely.Min(o => o.Hp);
        return forecast with { Outcomes = forecast.Outcomes.Where(o => o.Hp >= least).ToList() };
    }

    /// <summary>
    ///     Returns what <paramref name="gain"/> more block or HP on <paramref name="creature"/> is to you.
    ///     It is good on your side, and bad on an enemy.
    /// </summary>
    private static Change ChangeFor(Creature creature, int gain)
    {
        return (creature.Side == CombatSide.Player ? gain : -gain) switch
        {
            > 0 => Change.Better,
            < 0 => Change.Worse,
            _ => Change.None,
        };
    }

    /// <summary>
    ///     Returns how <paramref name="creature"/> ends in the worst way the round of
    ///     <paramref name="result"/> can go, or <see langword="null"/> without a forecast. Without a
    ///     receipt, it has the change in HP alone.
    /// </summary>
    internal static RoundEnd? EndOf(Creature creature, ForecastResult? result, string? cardId)
    {
        if (ForecastOf(creature, result) is not
            { } forecast)
            return null;

        return ReceiptOf(creature, result) is
            { } worst
            ? RoundEnd.Of(worst, cardId, poison, creature.Side == CombatSide.Player)
            : new RoundEnd(creature.Block, forecast.Outcomes.Max(o => o.Loss), 0, null, false);
    }

    private static Receipt? ReceiptOf(Creature creature, ForecastResult? result)
    {
        return CreatureMap.TryIdOf(creature) is
            { } id
            ? result?.Receipts.GetValueOrDefault(id)
            : null;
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
    ///     Returns the receipt of the worst way the round can go for <paramref name="creature"/>, if it
    ///     can change its HP or bring it block, or if block on your side stops a hit in it.
    /// </summary>
    private static Receipt? WorstOf(Creature creature, ForecastResult? result)
    {
        if (ForecastOf(creature, result) is not
            { } forecast)
            return null;

        Receipt? worst = ReceiptOf(creature, result);
        return forecast.Outcomes.Any(o => o.Loss != 0 || o.BlockArriving > 0)
            || (creature.Side == CombatSide.Player && worst?.Lines.Any(l => l.MeetsBlock) == true)
                ? worst
                : null;
    }

    /// <summary>
    ///     Whether the bar gets a line. The other players stand close together beside you, so their lines
    ///     are in the co-op list only. Yours is in both places.
    /// </summary>
    private static bool HasLine(BarMarks marks)
    {
        Creature creature = marks.Creature;
        return marks.Listed
            || creature.Side == CombatSide.Enemy
            || LocalContext.IsMe(creature)
            || LocalContext.IsMe(creature.PetOwner);
    }

    /// <summary>
    ///     Returns how far past the bar's right end a line can reach before it comes too close to the next
    ///     bar that the game hasn't turned off, or to the edge of the screen.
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
                // The game turns off the bar of a pet that nothing can target, such as your Byrdpip.
                if (other == marks || other.Listed || !other.Creature.IsAlive || !other.Bar.IsVisibleInTree())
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

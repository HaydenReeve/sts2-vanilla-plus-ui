using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Display;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Display;

/// <summary>What a figure in the tooltip is about.</summary>
internal enum TipColor
{
    /// <summary>
    ///     Block, or an attack, whose size block and HP can both pay for.
    /// </summary>
    Block,

    /// <summary>HP lost.</summary>
    Loss,

    /// <summary>HP regained.</summary>
    Gain,

    /// <summary>Neither, for words.</summary>
    None,
}

/// <summary>
///     Something that changes a creature's HP or block.
/// </summary>
/// <param name="Source">
///     What it is, named as <see cref="HpLoss.Source"/> names it.
/// </param>
/// <param name="Amount">
///     What it adds to block and HP: above zero for block and healing, and below zero for damage.
/// </param>
internal readonly record struct Term(string? Source, int Amount);

/// <summary>One icon of the tooltip and its figure.</summary>
/// <param name="Cause">
///     What the icon stands for, or <see langword="null"/> for block that goes: it clears, or it is
///     another creature's and stops a part of the hit. An attack's amount chooses its sword.
/// </param>
/// <param name="Figure">The figure as text.</param>
/// <param name="Color">What it is about.</param>
internal sealed record TipPart(Term? Cause, string Figure, TipColor Color)
{
    /// <summary>
    ///     How many alike the figure adds up, when the name of the cause goes before it, or 0 when it has
    ///     no name.
    /// </summary>
    public int Count { get; init; }

    /// <summary>
    ///     How many cards in a hand the figure is for each of, or 0 when it is the whole amount.
    /// </summary>
    public int Cards { get; init; }
}

/// <summary>
///     Some of what happens in a round, under one name.
/// </summary>
/// <param name="Name">
///     The name, or <see langword="null"/> when it is the same as the one above.
/// </param>
/// <param name="Effects">
///     The parts of each effect: what happens, then whatever changes it. They stay together.
/// </param>
/// <param name="Hp">The HP left after it.</param>
/// <param name="Block">The block left after it.</param>
/// <param name="Missing">
///     How much more HP the creature has needed by then, when it is dead.
/// </param>
internal sealed record TipMoment
    (string? Name, IReadOnlyList<IReadOnlyList<TipPart>> Effects, int Hp, int Block, int Missing);

/// <summary>
///     The tooltip of a creature: the worst way its round can go, in the order the game runs it.
/// </summary>
/// <param name="Hp">The HP now.</param>
/// <param name="Worst">
///     The least HP it can end on, which the line and the bar show.
/// </param>
/// <param name="Odds">
///     The chance of <paramref name="Worst"/>, or <see langword="null"/> when nothing else can happen.
/// </param>
/// <param name="Others">
///     The least and the most HP of every other way it can end, or <see langword="null"/> when there
///     is none.
/// </param>
/// <param name="Moments">What happens, in order.</param>
/// <param name="NotCounted">
///     The identifiers of what the forecast can't work out.
/// </param>
/// <param name="Next">
///     What comes for the creature in the next round, or <see langword="null"/> when nothing is known
///     to.
/// </param>
internal sealed record TipText
(
    int Hp,
    int Worst,
    string? Odds,
    (int Least, int Most)? Others,
    IReadOnlyList<TipMoment> Moments,
    IReadOnlyList<string> NotCounted,
    TipPart? Next = null
)
{
    /// <summary>
    ///     Writes the tooltip of <paramref name="forecast"/>, or returns <see langword="null"/> when there
    ///     is nothing to tell.
    /// </summary>
    /// <param name="forecast">What the round does to the creature.</param>
    /// <param name="worst">
    ///     The receipt of the worst way it can go. It is <see langword="null"/> when that way costs
    ///     nothing and brings nothing.
    /// </param>
    /// <param name="hp">The creature's HP now.</param>
    /// <param name="card">
    ///     The identifier and the name of the hovered card. Its own effects go under its name.
    /// </param>
    /// <param name="doom">
    ///     The identifier of Doom and how far the creature is from it, or <see langword="null"/> when it
    ///     has none.
    /// </param>
    /// <param name="phrases">
    ///     The words of the player's language, or <see langword="null"/> for English.
    /// </param>
    public static TipText? Of(
        CreatureForecast forecast,
        Receipt? worst,
        int hp,
        (string Id, string Name)? card,
        (string Id, DoomAhead Ahead)? doom = null,
        TipPhrases? phrases = null
    )
    {
        phrases ??= TipPhrases.In("eng");
        IReadOnlyList<ReceiptLine> lines = worst?.Lines ?? [];
        TipPart? next = doom is ({ } id, {
            IsDueNext: true,
        } ahead)
            ? new TipPart(new Term(id, 0), phrases.DueNextRound + (ahead.NextInDoubt ? "?" : ""), TipColor.None)
            {
                Count = 1,
            }
            : null;
        if (lines.Count == 0 && forecast.NotPreviewed.Count == 0 && next is null)
            return null;

        List<HpOutcome> others = forecast.Outcomes.Where(o => o.Hp != forecast.WorstHp).ToList();
        return new TipText(
            hp,
            forecast.WorstHp,
            others.Count == 0 ? null : forecast.Outcomes.First(o => o.Hp == forecast.WorstHp).Odds,
            others.Count == 0 ? null : (others.Min(o => o.Hp), others.Max(o => o.Hp)),
            MomentsOf(lines, card, doom?.Ahead, phrases),
            forecast.NotPreviewed,
            next
        );
    }

    /// <summary>
    ///     Returns what the tooltip tells of <paramref name="receipt"/> for a creature that doesn't lose
    ///     HP or get block: everything when its HP changes, and otherwise only the Doom that spares it.
    /// </summary>
    public static Receipt? WithoutLoss(Receipt? receipt)
    {
        return receipt is null || receipt.Lines.Any(l => l.HpChange != 0)
            ? receipt
            : receipt with { Lines = receipt.Lines.Where(l => l.Event == ReceiptEvent.Spared).ToList() };
    }

    /// <summary>
    ///     Returns a number with its sign, as the line writes it.
    /// </summary>
    public static string Signed(int amount)
    {
        return amount < 0 ? $"\u2212{-amount}" : $"+{amount}";
    }

    private static List<TipMoment> MomentsOf(
        IReadOnlyList<ReceiptLine> lines,
        (string Id, string Name)? card,
        DoomAhead? doom,
        TipPhrases phrases
    )
    {
        List<TipMoment> moments = [];
        List<IReadOnlyList<TipPart>> effects = [];
        string? told = null;
        int missing = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            ReceiptLine line = lines[i];
            effects.Add(
                line.Event == ReceiptEvent.Spared
                    ? [PartOf(line, doom, phrases)]
                    : PartsOf(line, line.Source != HpLoss.ATTACK && line.Source != card?.Id)
            );
            missing += line.Overkill;
            if (i + 1 < lines.Count && KeyOf(lines[i + 1]) == KeyOf(line))
                continue;

            string name = KeyOf(line).Name;
            moments.Add(new TipMoment(name == told ? null : name, effects, line.HpAfter, line.BlockAfter, missing));
            told = name;
            effects = [];
        }

        return moments;

        // Block that clears has a row of its own. Something in doubt goes under its odds, and Doom that spares the
        // creature has its doubt beside its number.
        (ReceiptMoment, bool, string Name) KeyOf(ReceiptLine line)
        {
            string name = card?.Id == line.Source && line.Source is not null ? card!.Value.Name :
                line.Certain || line.Event == ReceiptEvent.Spared ? NameOf(line.Moment, phrases) :
                string.Format(phrases.Chance, HpOutcome.OddsOf(line.Chance));
            return (line.Moment, line.Event == ReceiptEvent.BlockCleared, name);
        }
    }

    private static string NameOf(ReceiptMoment moment, TipPhrases phrases)
    {
        return moment switch
        {
            ReceiptMoment.PlayerTurnEnd => phrases.YourTurnEnds,
            ReceiptMoment.EnemyTurnStart => phrases.EnemyTurnStarts,
            ReceiptMoment.EnemyActions => phrases.EnemiesAct,
            ReceiptMoment.EnemyTurnEnd => phrases.EnemyTurnEnds,
            _ => phrases.YourTurnStarts,
        };
    }

    /// <summary>
    ///     Returns what Doom says as it comes due and leaves the creature alive: how much more damage it
    ///     would have taken.
    /// </summary>
    private static TipPart PartOf(ReceiptLine line, DoomAhead? doom, TipPhrases phrases)
    {
        int damage = doom?.Damage ?? line.HpAfter - line.Amount;
        string mark = doom?.DamageInDoubt == true ? "?" : "";
        return new TipPart(
            new Term(line.Source, 0),
            string.Format(phrases.AfterDamage, $"{damage}{mark}"),
            TipColor.None
        ) { Count = 1 };
    }

    /// <summary>
    ///     Returns the parts of one effect. An attack has its own size and then what each modifier adds.
    ///     Anything else has a sign for what it does to the creature, and so do its modifiers. When
    ///     <paramref name="named"/> says that the name of the cause goes with it, every figure is for all
    ///     alike.
    /// </summary>
    private static List<TipPart> PartsOf(ReceiptLine line, bool named)
    {
        if (line.Event == ReceiptEvent.BlockCleared)
            return [new TipPart(null, Signed(line.BlockChange), TipColor.Block)];

        if (line.Event == ReceiptEvent.Killed)
        {
            return
            [
                new TipPart(new Term(line.Source, line.HpChange), Signed(line.HpChange), TipColor.Loss)
                {
                    Count = named ? 1 : 0,
                },
            ];
        }

        bool isAttack = line.Source == HpLoss.ATTACK;
        bool isHit = line.Event == ReceiptEvent.Hit;
        int sign = isHit && !isAttack ? -1 : 1;
        // After a death, a loss is only part of what the creature still needed.
        TipColor color = line.HpChange > 0 ? TipColor.Gain :
            line.HpChange < line.Overkill && !isAttack ? TipColor.Loss : TipColor.Block;
        int each = named ? line.Times : 1;
        string times = line.Times > each ? $"x{line.Times}" : "";
        int whole = (line.Amount + line.Modifiers.Sum(m => m.Share)) * line.Times;

        TipPart[] stopped = line.OthersBlock > 0
            ? [new TipPart(null, Signed(-sign * line.OthersBlock), TipColor.Block)]
            : [];

        return
        [
            new TipPart(
                new Term(line.Source, isHit ? -whole : whole),
                (isAttack ? $"{line.Amount}" : Signed(sign * line.Amount * each / Math.Max(1, line.Cards))) + times,
                color
            ) { Count = named ? line.Times : 0, Cards = line.Cards },
            .. line.Modifiers.Select(m => Change(m with { Share = m.Share * each }, times)), .. stopped,
            .. line.HpModifiers.Select(m => Change(m, "")),
        ];

        TipPart Change(Modifier modifier, string suffix)
        {
            return new TipPart(new Term(modifier.Source, 0), Signed(sign * modifier.Share) + suffix, color);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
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
}

/// <summary>One icon of the tooltip and its figure.</summary>
/// <param name="Cause">
///     What the icon stands for, or <see langword="null"/> for block that clears, which nothing causes.
///     An attack's amount chooses its sword.
/// </param>
/// <param name="Figure">The figure as text.</param>
/// <param name="Color">What it is about.</param>
internal sealed record TipPart(Term? Cause, string Figure, TipColor Color);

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
///     The least and the most HP of every other way it can end, or <see langword="null"/> when there is
///     none.
/// </param>
/// <param name="Moments">What happens, in order.</param>
/// <param name="NotCounted">
///     The identifiers of what the forecast can't work out.
/// </param>
internal sealed record TipText
(
    int Hp,
    int Worst,
    string? Odds,
    (int Least, int Most)? Others,
    IReadOnlyList<TipMoment> Moments,
    IReadOnlyList<string> NotCounted
)
{
    /// <summary>
    ///     Writes the tooltip of <paramref name="forecast"/>, or returns <see langword="null"/> when there
    ///     is nothing to tell.
    /// </summary>
    /// <param name="forecast">What the round does to the creature.</param>
    /// <param name="worst">
    ///     The receipt of the worst way it can go, or <see langword="null"/> when it costs nothing and
    ///     brings nothing.
    /// </param>
    /// <param name="hp">The creature's HP now.</param>
    /// <param name="card">
    ///     The identifier and the name of the hovered card, whose own effects go under its name.
    /// </param>
    public static TipText? Of(CreatureForecast forecast, Receipt? worst, int hp, (string Id, string Name)? card)
    {
        IReadOnlyList<ReceiptLine> lines = worst?.Lines ?? [];
        if (lines.Count == 0 && forecast.NotPreviewed.Count == 0)
            return null;

        List<HpOutcome> others = forecast.Outcomes.Where(o => o.Hp != forecast.WorstHp).ToList();
        return new TipText(
            hp,
            forecast.WorstHp,
            others.Count == 0 ? null : forecast.Outcomes.First(o => o.Hp == forecast.WorstHp).Odds,
            others.Count == 0 ? null : (others.Min(o => o.Hp), others.Max(o => o.Hp)),
            MomentsOf(lines, card),
            forecast.NotPreviewed
        );
    }

    /// <summary>
    ///     Returns a number with its sign, as the line writes it.
    /// </summary>
    public static string Signed(int amount)
    {
        return amount < 0 ? $"\u2212{-amount}" : $"+{amount}";
    }

    private static List<TipMoment> MomentsOf(IReadOnlyList<ReceiptLine> lines, (string Id, string Name)? card)
    {
        List<TipMoment> moments = [];
        List<IReadOnlyList<TipPart>> effects = [];
        string? told = null;
        int missing = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            ReceiptLine line = lines[i];
            effects.Add(PartsOf(line));
            missing += line.Overkill;
            if (i + 1 < lines.Count && KeyOf(lines[i + 1]) == KeyOf(line))
                continue;

            string name = KeyOf(line).Name;
            moments.Add(
                new TipMoment(name == told ? null : name, effects, line.HpAfter, line.BlockAfter, missing)
            );
            told = name;
            effects = [];
        }

        return moments;

        // Block that clears has a row of its own. Something in doubt goes under its odds.
        (ReceiptMoment, bool, string Name) KeyOf(ReceiptLine line)
        {
            string name = card?.Id == line.Source && line.Source is not null ? card!.Value.Name
                : line.Certain ? NameOf(line.Moment)
                : $"{HpOutcome.OddsOf(line.Chance)} chance";
            return (line.Moment, line.Event == ReceiptEvent.BlockCleared, name);
        }
    }

    private static string NameOf(ReceiptMoment moment)
    {
        return moment switch
        {
            ReceiptMoment.PlayerTurnEnd => "Your turn ends",
            ReceiptMoment.EnemyTurnStart => "Enemies\u2019 turn starts",
            ReceiptMoment.EnemyActions => "Enemies act",
            ReceiptMoment.EnemyTurnEnd => "Enemies\u2019 turn ends",
            _ => "Your turn starts",
        };
    }

    /// <summary>
    ///     Returns the parts of one effect. An attack has its own size and then what each modifier adds.
    ///     Anything else has a sign for what it does to the creature, and so do its modifiers.
    /// </summary>
    private static List<TipPart> PartsOf(ReceiptLine line)
    {
        if (line.Event == ReceiptEvent.BlockCleared)
            return [new TipPart(null, Signed(line.BlockChange), TipColor.Block)];
        if (line.Event == ReceiptEvent.Killed)
            return [new TipPart(new Term(line.Source, line.HpChange), Signed(line.HpChange), TipColor.Loss)];

        bool isAttack = line.Source == HpLoss.ATTACK;
        bool isHit = line.Event == ReceiptEvent.Hit;
        int sign = isHit && !isAttack ? -1 : 1;
        // After a death, a loss is only part of what the creature still needed.
        TipColor color = line.HpChange > 0 ? TipColor.Gain
            : line.HpChange < line.Overkill && !isAttack ? TipColor.Loss
            : TipColor.Block;
        string times = line.Times > 1 ? $"x{line.Times}" : "";
        int whole = (line.Amount + line.Modifiers.Sum(m => m.Share)) * line.Times;

        return
        [
            new TipPart(
                new Term(line.Source, isHit ? -whole : whole),
                (isAttack ? $"{line.Amount}" : Signed(sign * line.Amount)) + times,
                color
            ),
            .. line.Modifiers.Select(m => Change(m, times)), .. line.HpModifiers.Select(m => Change(m, "")),
        ];

        TipPart Change(Modifier modifier, string each)
        {
            return new TipPart(
                new Term(modifier.Source, 0) { Of = line.Source ?? "" },
                Signed(sign * modifier.Share) + each,
                color
            );
        }
    }
}

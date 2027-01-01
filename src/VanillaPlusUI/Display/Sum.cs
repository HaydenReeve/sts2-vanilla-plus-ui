using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Display;

/// <summary>
///     What a cause does, in the order that a line has its totals.
/// </summary>
internal enum TermKind
{
    /// <summary>It gives block.</summary>
    Block,

    /// <summary>
    ///     It costs HP or block, or it changes what an attack does.
    /// </summary>
    Damage,

    /// <summary>It gives HP back.</summary>
    Healing,
}

/// <summary>
///     One icon and number of a <see cref="Sum"/>.
/// </summary>
/// <param name="Source">
///     What it stands for, named as <see cref="HpLoss.Source"/> names it.
/// </param>
/// <param name="Amount">
///     What it adds to block and HP: above zero for block and healing, and below zero for damage.
/// </param>
internal readonly record struct Term(string? Source, int Amount)
{
    /// <summary>
    ///     The source whose damage this one changes, for a modifier such as Vulnerable.
    /// </summary>
    public string? Of { get; init; }

    /// <summary>
    ///     Whether it is an attack, or a modifier of one.
    /// </summary>
    public bool IsAttack => Source == HpLoss.ATTACK || Of == HpLoss.ATTACK;

    /// <summary>
    ///     Whether a card that causes it is drawn as one, and not as a sword.
    /// </summary>
    public bool ShowsCard { get; init; }

    /// <summary>Whether it may not happen.</summary>
    public bool InDoubt { get; init; }

    /// <summary>
    ///     Whether a hovered card stops it, so it is shown but not part of the sum.
    /// </summary>
    public bool Stopped { get; init; }

    /// <summary>Whether it is block that the creature gains.</summary>
    public bool IsBlock { get; init; }

    /// <summary>
    ///     Whether it stands for several causes of its <see cref="Kind"/>. It has no source then.
    /// </summary>
    public bool IsTotal { get; init; }

    /// <summary>What it does.</summary>
    public TermKind Kind =>
        IsBlock ? TermKind.Block : Amount < 0 || Of is not null ? TermKind.Damage : TermKind.Healing;

    /// <summary>
    ///     What it stands for, whatever it does in all.
    /// </summary>
    public (string?, string?, bool) Cause => (Source, Of, IsBlock);

    /// <summary>
    ///     Whether <paramref name="other"/> stands for the same thing.
    /// </summary>
    public bool HasCauseOf(Term other)
    {
        return Cause == other.Cause;
    }
}

/// <summary>
///     What the worst way the round can go does to a creature, as the line beside its bar lists it.
///     When the line has the block left, the block on the shield and the terms add up to that and the
///     change in HP. Otherwise they add up to the change in HP alone, and an attack that block stops in
///     full isn't there, because nothing that costs HP met it.
/// </summary>
/// <param name="Terms">
///     The terms from left to right: block still to come, attacks with their modifiers, attacks in
///     doubt, and every other cause. A cause without an effect has none.
/// </param>
internal sealed record Sum(IReadOnlyList<Term> Terms)
{
    /// <summary>
    ///     The sum of a creature that nothing happens to.
    /// </summary>
    public static readonly Sum Nothing = new([]);

    /// <summary>
    ///     What the attacks do in all, with everything that changes them, and whether block stops
    ///     them or not.
    /// </summary>
    public int Attacks => Whole.Where(t => t.IsAttack).Sum(t => t.Amount);

    /// <summary>
    ///     Every cause in the round with all that it does before anything stops it.
    /// </summary>
    private IReadOnlyList<Term> Whole { get; init; } = [];

    /// <summary>
    ///     Returns how much more HP and block the cause of <paramref name="term"/> leaves than in
    ///     <paramref name="before"/>. A cause that only one of the two has a term for, because block stops
    ///     it in the other, is compared by all that it does. When an attack splits from its modifiers in
    ///     only one of the two, they count as one. More block can meet more of an attack, and a card
    ///     can make the attack less certain. Neither makes it worse.
    /// </summary>
    public int GainOver(Sum before, Term term)
    {
        Func<Term, bool> isPart = SplitsAsIn(before, term.Source)
            ? term.HasCauseOf
            : t => (t.Of ?? t.Source) == term.Source;
        int whole = AmountIn(Whole) - AmountIn(before.Whole);
        if (!before.Terms.Any(isPart) || !Terms.Any(isPart))
            return whole;

        int told = AmountIn(Terms) - AmountIn(before.Terms);
        return told < 0 && whole >= 0 ? 0 : told;

        int AmountIn(IReadOnlyList<Term> terms)
        {
            return terms.Where(isPart).Sum(t => t.Amount);
        }
    }

    /// <summary>
    ///     Returns how much more HP and block all causes of <paramref name="kind"/> leave than in
    ///     <paramref name="before"/>, with each compared as <see cref="GainOver(Sum, Term)"/> does.
    /// </summary>
    public int GainOver(Sum before, TermKind kind)
    {
        return Terms
            .Concat(before.Terms)
            .Where(t => t.Kind == kind)
            .DistinctBy(t => t.Cause)
            .Sum(t => GainOver(before, t));
    }

    /// <summary>
    ///     Returns one term for each kind among <paramref name="terms"/>, which add up to the same. A kind
    ///     with one cause keeps that cause.
    /// </summary>
    public static IReadOnlyList<Term> TotalsOf(IEnumerable<Term> terms)
    {
        return terms
            .GroupBy(t => t.Kind)
            .OrderBy(k => k.Key)
            .Select(k => k.ToList() is [var only]
                ? only
                : new Term(null, k.Sum(t => t.Amount))
                {
                    IsBlock = k.Key == TermKind.Block, IsTotal = true, InDoubt = k.Any(t => t.InDoubt),
                }
            )
            .Where(t => t.Amount != 0)
            .ToList();
    }

    /// <summary>
    ///     Whether each modifier that changes <paramref name="source"/> in both rounds has a term either
    ///     in both lines or in neither. What a summon takes of an attack leaves the rest in one piece.
    /// </summary>
    private bool SplitsAsIn(Sum before, string? source)
    {
        return Whole
            .Where(t => t.Of is not null && t.Of == source && before.Whole.Any(t.HasCauseOf))
            .All(t => Terms.Any(t.HasCauseOf) == before.Terms.Any(t.HasCauseOf));
    }

    /// <summary>
    ///     Adds up <paramref name="worst"/>. A modifier gets a term of its own when
    ///     <paramref name="standsApart"/> says so, and is part of the damage it changes otherwise.
    /// </summary>
    /// <param name="worst">
    ///     The receipt of the worst way the round can go.
    /// </param>
    /// <param name="card">
    ///     The hovered card's identifier, whose block is in the shield already.
    /// </param>
    /// <param name="endsInBlock">
    ///     Whether the line tells the block left, so that everything which changes it counts.
    /// </param>
    /// <param name="standsApart">
    ///     Whether a modifier has a term of its own.
    /// </param>
    public static Sum Of(Receipt worst, string? card, bool endsInBlock, Func<string, bool> standsApart)
    {
        ILookup<bool, ReceiptLine> lines = worst.Lines.ToLookup(l => l.IsBlockFrom(card));
        return new Sum(
            endsInBlock
                ? TermsOf(lines[false], l => l.Moment < ReceiptMoment.PlayerTurnStart, standsApart)
                : LossOf(worst, lines, standsApart)
        ) { Whole = WholeOf(lines[false], standsApart) };
    }

    /// <summary>
    ///     Returns the attack damage that <paramref name="dealers"/> do in <paramref name="worst"/>,
    ///     before block.
    /// </summary>
    public static int AttacksBy(Receipt worst, Func<CreatureId, bool> dealers)
    {
        return worst
            .Lines.Where(l => l.Source == HpLoss.ATTACK
                && l.Dealer is
                    { } dealer
                && dealers(dealer)
            )
            .Sum(l => l.Damage);
    }

    /// <summary>
    ///     Returns the terms that make up the HP lost in <paramref name="worst"/>. Its
    ///     <paramref name="lines"/> are apart by whether they are a hovered card's block.
    /// </summary>
    private static List<Term> LossOf(
        Receipt worst,
        ILookup<bool, ReceiptLine> lines,
        Func<string, bool> standsApart
    )
    {
        (HashSet<ReceiptLine> spent, bool blockIsSpent) = Spent(worst.Lines);
        List<Term> terms = TermsOf(lines[false], spent.Contains, standsApart);
        int shield = worst.Block + lines[true].Sum(l => l.BlockChange);

        // An effect that takes or gives block in some other way would leave a sum that isn't true. What each cause
        // costs always adds up.
        return terms.Sum(t => t.Amount) + (blockIsSpent ? shield : 0) == -worst.Lines.Sum(l => l.Loss)
            ? terms
            : TermsOf(worst.Lines, _ => false, standsApart);
    }

    /// <summary>
    ///     Finds the lines whose block is used up by the time a hit costs HP, and whether that goes for
    ///     the block the creature starts with. Block is one pool until it clears, so a hit that gets past
    ///     it has emptied it, and every gain and every hit before then counts.
    /// </summary>
    private static (HashSet<ReceiptLine> Lines, bool StartingBlock) Spent(IReadOnlyList<ReceiptLine> lines)
    {
        HashSet<ReceiptLine> spent = new(ReferenceEqualityComparer.Instance);
        List<ReceiptLine> pool = [];
        HashSet<string?> blocked = [];
        bool first = true;
        bool startingBlock = false;

        foreach (ReceiptLine line in lines)
        {
            if (line.Event == ReceiptEvent.BlockCleared)
            {
                pool.Clear();
                blocked.Clear();
                first = false;
                continue;
            }

            if (line.BlockChange != 0)
                pool.Add(line);
            if (line.BlockChange < 0)
                blocked.Add(line.Source);

            // Damage that no block stops gets past a full shield and says nothing about it.
            if (line.Loss <= 0 || !blocked.Contains(line.Source))
                continue;

            spent.UnionWith(pool);
            startingBlock |= first;
        }

        return (spent, startingBlock);
    }

    /// <summary>
    ///     Returns a term for each cause among <paramref name="lines"/>. The block of a line counts when
    ///     <paramref name="counts"/> says so, and is left out otherwise.
    /// </summary>
    private static List<Term> TermsOf(
        IEnumerable<ReceiptLine> lines,
        Func<ReceiptLine, bool> counts,
        Func<string, bool> standsApart
    )
    {
        List<Term> gains = [];
        List<Term> attacks = [];
        List<Term> attacksInDoubt = [];
        List<Term> others = [];

        foreach (ReceiptLine line in lines)
        {
            bool inDoubt = !line.Certain;
            int amount = -line.Loss + (counts(line) ? line.BlockChange : 0);

            if (line.Event == ReceiptEvent.BlockGained)
            {
                Add(gains, new Term(line.Source, amount) { InDoubt = inDoubt, IsBlock = true });
                continue;
            }

            List<Term> group = line.Source != HpLoss.ATTACK ? others : inDoubt ? attacksInDoubt : attacks;
            // Only the whole damage of a hit splits into its parts. What a hit costs after a cap doesn't.
            List<Term> apart = !inDoubt && -amount == line.Damage ? ApartFrom(line, standsApart) : [];
            Add(group, new Term(line.Source, amount - apart.Sum(t => t.Amount)) { InDoubt = inDoubt });
            foreach (Term modifier in apart)
                Add(group, modifier);
        }

        return [.. gains, .. attacks, .. attacksInDoubt, .. others];
    }

    /// <summary>
    ///     Returns a term for each cause among <paramref name="lines"/> with all that it does. Any that
    ///     clears block isn't one.
    /// </summary>
    private static List<Term> WholeOf(IEnumerable<ReceiptLine> lines, Func<string, bool> standsApart)
    {
        List<Term> whole = [];

        foreach (ReceiptLine line in lines.Where(l => l.Event != ReceiptEvent.BlockCleared))
        {
            bool isHit = line.Event == ReceiptEvent.Hit;
            List<Term> apart = isHit ? ApartFrom(line, standsApart) : [];
            int amount = isHit ? -line.Damage : line.HpChange + line.BlockChange;
            bool isBlock = line.Event == ReceiptEvent.BlockGained;
            Add(whole, new Term(line.Source, amount - apart.Sum(t => t.Amount)) { IsBlock = isBlock });
            foreach (Term modifier in apart)
                Add(whole, modifier);
        }

        return whole;
    }

    /// <summary>
    ///     Returns the terms of the modifiers of <paramref name="line"/> that stand apart from it. None
    ///     does when they are more than the damage that Intangible leaves, because the hit would have a
    ///     plus then.
    /// </summary>
    private static List<Term> ApartFrom(ReceiptLine line, Func<string, bool> standsApart)
    {
        List<Term> apart = line
            .Modifiers.Where(m => m.Source is not null && standsApart(m.Source))
            .Select(m => new Term(m.Source, -m.Share * line.Times) { Of = line.Source })
            .ToList();
        return -apart.Sum(t => t.Amount) > line.Damage ? [] : apart;
    }

    /// <summary>
    ///     Adds <paramref name="term"/> to the one for the same cause, or to the end.
    /// </summary>
    private static void Add(List<Term> terms, Term term)
    {
        if (term.Amount == 0)
            return;

        int same = terms.FindIndex(t => t with { Amount = 0 } == term with { Amount = 0 });
        if (same < 0)
            terms.Add(term);
        else
            terms[same] = term with { Amount = terms[same].Amount + term.Amount };
    }
}

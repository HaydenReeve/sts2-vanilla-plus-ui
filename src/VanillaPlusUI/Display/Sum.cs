using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Display;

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
    ///     The chance that the creature dies, which such a term has in place of a number.
    /// </summary>
    public string? DeathOdds { get; init; }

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

    /// <summary>
    ///     Whether <paramref name="other"/> stands for the same thing.
    /// </summary>
    public bool HasCauseOf(Term other)
    {
        return Source == other.Source && Of == other.Of;
    }
}

/// <summary>
///     What the worst way the round can go costs a creature or gives it, as the sum on the line beside
///     its bar. The terms add up to the change in HP, together with <see cref="Block"/> when that is
///     used up. Block that stops every hit in full isn't part of the sum, because nothing that costs HP
///     met it. When nothing costs HP, the terms, and the block can add up to <see cref="Left"/>.
/// </summary>
/// <param name="Block">
///     The block the shield shows: what the creature has now, and what the hovered card gives.
/// </param>
/// <param name="Terms">
///     The terms from left to right: block still to come, attacks with their modifiers, attacks in
///     doubt, and every other cause. A cause that costs nothing has none.
/// </param>
/// <param name="Loss">
///     The HP lost, plus all that would still have to be stopped after a death. It is below zero for a
///     creature that ends with more.
/// </param>
/// <param name="PoisonLoss">
///     The part of the HP lost that Poison takes.
/// </param>
internal sealed record Sum(int Block, IReadOnlyList<Term> Terms, int Loss, int PoisonLoss)
{
    /// <summary>
    ///     The sum of a creature that nothing happens to.
    /// </summary>
    public static readonly Sum Nothing = new(0, [], 0, 0);

    /// <summary>
    ///     How much of <see cref="Block"/> is left after the last hit that meets it, or
    ///     <see langword="null"/> when no hit does.
    /// </summary>
    public int? Left { get; private init; }

    /// <summary>
    ///     Whether block stops every hit, so that the terms and the block add up to <see cref="Left"/>.
    /// </summary>
    public bool EndsInBlock { get; private init; }

    /// <summary>
    ///     Whether the terms add up to something: a change in HP, or the block left.
    /// </summary>
    public bool HasResult => Loss != 0 || EndsInBlock;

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
    ///     Returns how much more the creature is left with than in <paramref name="before"/>: block when
    ///     both sums end in it, or when this one does and the HP is the same, and HP otherwise.
    /// </summary>
    public int GainOver(Sum before)
    {
        return EndsInBlock && (before.EndsInBlock || Loss == before.Loss)
            ? (Left ?? Block) - (before.Left ?? before.Block)
            : before.Loss - Loss;
    }

    /// <summary>
    ///     Returns how much more HP and block the cause of <paramref name="term"/> leaves than in
    ///     <paramref name="before"/>. A cause that has no term there, because block stops it, is compared
    ///     by all that it does.
    /// </summary>
    public int GainOver(Sum before, Term term)
    {
        return before.Terms.Any(term.HasCauseOf)
            ? AmountIn(Terms) - AmountIn(before.Terms)
            : AmountIn(Whole) - AmountIn(before.Whole);

        int AmountIn(IReadOnlyList<Term> terms)
        {
            return terms.Where(term.HasCauseOf).Sum(t => t.Amount);
        }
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
    /// <param name="poison">The identifier of the game's Poison.</param>
    /// <param name="standsApart">
    ///     Whether a modifier has a term of its own.
    /// </param>
    /// <param name="mayEndInBlock">
    ///     Whether the sum <see cref="EndsInBlock"/> when it can.
    /// </param>
    public static Sum Of(
        Receipt worst,
        string? card,
        string poison,
        Func<string, bool> standsApart,
        bool mayEndInBlock = false
    )
    {
        ILookup<bool, ReceiptLine> lines = worst.Lines.ToLookup(l => IsBlockOf(card, l));
        int block = worst.Block + lines[true].Sum(l => l.BlockChange);
        int loss = worst.Lines.Sum(Cost);
        int poisoned = -worst.Lines.Where(l => l.Source == poison).Sum(l => l.HpChange);

        (HashSet<ReceiptLine> spent, bool blockIsSpent) = Spent(worst.Lines);
        List<Term> terms = TermsOf(lines[false], spent, standsApart);

        // An effect that takes or gives block in some other way would leave a sum that isn't true. What each cause
        // costs always adds up.
        if (terms.Sum(t => t.Amount) + (blockIsSpent ? block : 0) != -loss)
            terms = TermsOf(worst.Lines, [], standsApart);

        List<ReceiptLine> uncleared = worst.Lines.TakeWhile(l => l.Event != ReceiptEvent.BlockCleared).ToList();
        int last = uncleared.FindLastIndex(l => l.MeetsBlock);
        // A hit that a summon or Buffer takes the rest of gets past the block too.
        bool endsInBlock = mayEndInBlock
            && loss <= 0
            && last >= 0
            && uncleared.TrueForAll(l => l.Event != ReceiptEvent.Hit || Damage(l) == -l.BlockChange);

        if (endsInBlock)
        {
            List<ReceiptLine> met = uncleared
                .Take(last + 1)
                .Where(l => l.BlockChange != 0 && !IsBlockOf(card, l))
                .ToList();
            terms = TermsOf(met, [.. met], standsApart);
        }

        return new Sum(block, terms, loss, poisoned)
        {
            Left = last < 0
                ? null
                : uncleared[last].BlockAfter
                + uncleared.Skip(last + 1).Where(l => IsBlockOf(card, l)).Sum(l => l.BlockChange),
            EndsInBlock = endsInBlock,
            Whole = WholeOf(lines[false], standsApart),
        };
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
            .Sum(Damage);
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
            if (Cost(line) <= 0 || !blocked.Contains(line.Source))
                continue;

            spent.UnionWith(pool);
            startingBlock |= first;
        }

        return (spent, startingBlock);
    }

    /// <summary>
    ///     Returns a term for each cause among <paramref name="lines"/>. The block in
    ///     <paramref name="spent"/> counts, and the rest of it is left out.
    /// </summary>
    private static List<Term> TermsOf(
        IEnumerable<ReceiptLine> lines,
        HashSet<ReceiptLine> spent,
        Func<string, bool> standsApart
    )
    {
        List<Term> gains = [];
        List<Term> attacks = [];
        List<Term> attacksInDoubt = [];
        List<Term> others = [];

        foreach (ReceiptLine line in lines)
        {
            bool counts = spent.Contains(line);
            bool inDoubt = !line.Certain;
            int amount = -Cost(line) + (counts ? line.BlockChange : 0);

            if (line.Event == ReceiptEvent.BlockGained)
            {
                Add(gains, new Term(line.Source, amount) { InDoubt = inDoubt });
                continue;
            }

            List<Term> group = line.Source != HpLoss.ATTACK ? others : inDoubt ? attacksInDoubt : attacks;
            // Only the whole damage of a hit splits into its parts. What a hit costs after a cap doesn't.
            List<Term> apart = !inDoubt && -amount == Damage(line) ? ApartFrom(line, standsApart) : [];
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
            int amount = isHit ? -Damage(line) : line.HpChange + line.BlockChange;
            Add(whole, new Term(line.Source, amount - apart.Sum(t => t.Amount)));
            foreach (Term modifier in apart)
                Add(whole, modifier);
        }

        return whole;
    }

    /// <summary>
    ///     Returns the terms of the modifiers of <paramref name="line"/> that stand apart from it.
    /// </summary>
    private static List<Term> ApartFrom(ReceiptLine line, Func<string, bool> standsApart)
    {
        return line
            .Modifiers.Where(m => m.Source is not null && standsApart(m.Source))
            .Select(m => new Term(m.Source, -m.Share * line.Times) { Of = line.Source })
            .ToList();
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

    /// <summary>
    ///     Whether <paramref name="line"/> is block that the hovered <paramref name="card"/> gives.
    /// </summary>
    private static bool IsBlockOf(string? card, ReceiptLine line)
    {
        return card is not null && line.Source == card && line.Event == ReceiptEvent.BlockGained;
    }

    private static int Cost(ReceiptLine line)
    {
        return line.Overkill - line.HpChange;
    }

    private static int Damage(ReceiptLine line)
    {
        return (line.Amount + line.Modifiers.Sum(m => m.Share)) * line.Times;
    }
}

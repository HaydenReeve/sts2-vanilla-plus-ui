using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.InteropServices;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Whether two lines tell the same thing: the same cause does the same amount in the same moment.
///     What it costs doesn't count, because that depends on what came before it, such as how much
///     block or Buffer is left. This rule alone decides which hits share a line, and how likely a line
///     is.
/// </summary>
internal sealed class SameThing : IEqualityComparer<ReceiptLine>
{
    /// <summary>The one instance of the rule.</summary>
    public static readonly SameThing Rule = new();

    private SameThing() { }

    /// <inheritdoc/>
    public bool Equals(ReceiptLine? first, ReceiptLine? second)
    {
        return first!.Moment == second!.Moment
            && first.Event == second.Event
            && first.Source == second.Source
            && first.Dealer == second.Dealer
            && first.Amount == second.Amount
            && first.Modifiers.SequenceEqual(second.Modifiers);
    }

    /// <inheritdoc/>
    public int GetHashCode(ReceiptLine line)
    {
        return HashCode.Combine(line.Moment, line.Event, line.Source, line.Dealer, line.Amount);
    }
}

/// <summary>
///     One way the round can go for the creature. Two are equal when their receipts read the same.
/// </summary>
internal sealed class Trail : IEquatable<Trail>
{
    /// <summary>
    ///     The trail of a creature that nothing has happened to.
    /// </summary>
    public static readonly Trail Empty = new([], default(Aftermath), 0);

    private readonly int hash;

    /// <summary>
    ///     Everything that happened so far, in order, with a line for each hit.
    /// </summary>
    public ImmutableArray<ReceiptLine> Lines { get; }

    /// <summary>
    ///     What the creature would have been through since it died, had it stood.
    /// </summary>
    public Aftermath Aftermath { get; }

    private Trail(ImmutableArray<ReceiptLine> lines, Aftermath aftermath, int hash)
    {
        Lines = lines;
        Aftermath = aftermath;
        this.hash = hash;
    }

    /// <inheritdoc/>
    public bool Equals(Trail? other)
    {
        return other is not null
            && hash == other.hash
            && Aftermath == other.Aftermath
            && Lines.Length == other.Lines.Length
            && Lines
                .Zip(other.Lines)
                .All(pair => pair.First.HpChange == pair.Second.HpChange
                    && pair.First.BlockChange == pair.Second.BlockChange
                    && pair.First.Overkill == pair.Second.Overkill
                    && pair.First.OthersBlock == pair.Second.OthersBlock
                    && SameThing.Rule.Equals(pair.First, pair.Second)
                    && pair.First.HpModifiers.SequenceEqual(pair.Second.HpModifiers)
                );
    }

    /// <summary>
    ///     Returns this trail with <paramref name="line"/> at its end, unless the line is for a kill after
    ///     the death that asks for no more HP. <paramref name="change"/> says what became of the
    ///     aftermath.
    /// </summary>
    public Trail With(ReceiptLine? line, Func<Aftermath, Aftermath> change)
    {
        Aftermath aftermath = change(Aftermath);
        int overkill = aftermath.Overkill - Aftermath.Overkill;
        return line is null || (line.Event == ReceiptEvent.Killed && line.HpChange == 0 && overkill == 0)
            ? new Trail(Lines, aftermath, HashCode.Combine(hash, aftermath))
            : new Trail(
                Lines.Add(line with { Overkill = overkill }),
                aftermath,
                HashCode.Combine(hash, SameThing.Rule.GetHashCode(line), line.HpChange, line.BlockChange, aftermath)
            );
    }

    /// <summary>
    ///     Returns the HP that the creature ends on when it has <paramref name="hp"/> before this trail.
    /// </summary>
    public int EndFrom(int hp)
    {
        return Lines.LastOrDefault()?.HpAfter ?? hp;
    }

    /// <summary>
    ///     Returns what is left of this trail once the creature has gone to <paramref name="hp"/> and
    ///     <paramref name="block"/>, or <see langword="null"/> when that isn't what comes next in it. The
    ///     game takes the block of a hit before its HP, and the hit is still to come between the two. Once
    ///     the players' next turn starts, any block fits, because the game clears what the round left of
    ///     it, and the forecast doesn't count what they gain then.
    /// </summary>
    public Trail? After(int hp, int block)
    {
        int next = 0;
        while (next < Lines.Length && !Changes(Lines[next]))
            next++;

        if (next == Lines.Length)
            return null;

        ReceiptLine line = Lines[next];
        if (line.Moment == ReceiptMoment.PlayerTurnStart && line.BlockAfter != block)
            return From([.. Lines.Select(l => l with { BlockAfter = block })]).After(hp, block);

        if (line.HpAfter == hp && (line.BlockAfter == block || hp == 0))
            return From(Lines.RemoveRange(0, next + 1));

        return line.HpAfter - line.HpChange == hp && line.BlockAfter == block ? this : null;
    }

    /// <summary>
    ///     Returns this trail without the lines that <paramref name="isOver"/> names, or
    ///     <see langword="null"/> when one of them would have changed the creature.
    /// </summary>
    public Trail? Without(Func<ReceiptLine, bool> isOver)
    {
        return Lines.Any(l => isOver(l) && Changes(l)) ? null : From(Lines.RemoveAll(l => isOver(l)));
    }

    /// <summary>
    ///     Whether the game shows <paramref name="line"/> on the creature. It doesn't show what the
    ///     creature would still have been through after its death.
    /// </summary>
    private static bool Changes(ReceiptLine line)
    {
        return line.HpChange != 0 || (line.BlockChange != 0 && line.HpAfter > 0);
    }

    private Trail From(ImmutableArray<ReceiptLine> lines)
    {
        return new Trail(
            lines,
            Aftermath,
            lines.Aggregate(
                Aftermath.GetHashCode(),
                (sum, line) => HashCode.Combine(sum, SameThing.Rule.GetHashCode(line), line.HpChange, line.BlockChange)
            )
        );
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return Equals(obj as Trail);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return hash;
    }
}

/// <summary>
///     Every way the creature can have come to one branch of the forecast. The weights sum to one,
///     less any dropped to stay within <see cref="MOST"/>.
/// </summary>
internal sealed class Trails
{
    /// <summary>
    ///     How many trails one branch keeps. Past it, the least likely are dropped.
    /// </summary>
    private const int MOST = 32;

    /// <summary>
    ///     The one way a creature has come to the start of the round.
    /// </summary>
    public static readonly Trails Start = new([(Trail.Empty, 1d)]);

    /// <summary>Each trail, with its weight.</summary>
    public IReadOnlyList<(Trail Trail, double Weight)> All { get; }

    private Trails(IReadOnlyList<(Trail Trail, double Weight)> all)
    {
        All = all;
    }

    /// <summary>
    ///     Returns these trails, each after the same effect. See <see cref="Receipts.Trail.With"/>.
    /// </summary>
    public Trails With(ReceiptLine? line, Func<Aftermath, Aftermath> change)
    {
        return new Trails(All.Select(t => (t.Trail.With(line, change), t.Weight)).ToList());
    }

    /// <summary>
    ///     Returns the trails of two merged branches, where <paramref name="share"/> of the merged chance
    ///     comes from <paramref name="other"/>.
    /// </summary>
    public Trails MergedWith(Trails other, double share)
    {
        // Most merged branches differ in other creatures only.
        if (other == this)
            return this;

        Dictionary<Trail, double> merged = new();
        Add(merged, 1d - share);
        other.Add(merged, share);
        return new Trails(merged.OrderByDescending(t => t.Value).Take(MOST).Select(t => (t.Key, t.Value)).ToList());
    }

    /// <summary>
    ///     Adds these trails to <paramref name="total"/>, with each weight scaled by
    ///     <paramref name="share"/>.
    /// </summary>
    public void Add(Dictionary<Trail, double> total, double share)
    {
        foreach ((Trail trail, double weight) in All)
            CollectionsMarshal.GetValueRefOrAddDefault(total, trail, out _) += weight * share;
    }
}

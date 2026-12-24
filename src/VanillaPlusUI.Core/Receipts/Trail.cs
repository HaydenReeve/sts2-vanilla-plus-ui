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
///     block or Buffer is left. This rule alone decides which hits share a line, how likely a line is,
///     and what else the round can hold.
/// </summary>
internal sealed class SameThing : IEqualityComparer<ReceiptLine>
{
    public static readonly SameThing Rule = new();

    private SameThing() { }

    public bool Equals(ReceiptLine? first, ReceiptLine? second)
    {
        return first!.Moment == second!.Moment
            && first.Event == second.Event
            && first.Source == second.Source
            && first.Dealer == second.Dealer
            && first.Amount == second.Amount
            && first.Modifiers.SequenceEqual(second.Modifiers);
    }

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
    public static readonly Trail Empty = new([], new History([], 0, default(Aftermath), 1d), 0);

    private readonly int hash;

    /// <summary>
    ///     Everything that happened so far, in order, with a line for each hit.
    /// </summary>
    public ImmutableArray<ReceiptLine> Lines { get; }

    /// <summary>
    ///     What the bar shows of this trail, added up as the forecast adds up its histories.
    /// </summary>
    public History Past { get; }

    private Trail(ImmutableArray<ReceiptLine> lines, History past, int hash)
    {
        Lines = lines;
        Past = past;
        this.hash = hash;
    }

    public bool Equals(Trail? other)
    {
        return other is not null
            && hash == other.hash
            && Past.Aftermath == other.Past.Aftermath
            && Lines.Length == other.Lines.Length
            && Lines
                .Zip(other.Lines)
                .All(pair => pair.First.HpChange == pair.Second.HpChange
                    && pair.First.BlockChange == pair.Second.BlockChange
                    && pair.First.Overkill == pair.Second.Overkill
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
        Aftermath aftermath = change(Past.Aftermath);
        int overkill = aftermath.Overkill - Past.Aftermath.Overkill;
        if (line is null || (line.Event == ReceiptEvent.Killed && line.HpChange == 0 && overkill == 0))
            return new Trail(Lines, Past with { Aftermath = aftermath }, HashCode.Combine(hash, aftermath));

        History past = Past with { Aftermath = aftermath };
        if (line.HpChange != 0)
            past = past.WithHpLost(-line.HpChange, line.Source);

        if (line.Moment < ReceiptMoment.EnemyActions)
        {
            past = line.Event switch
            {
                ReceiptEvent.BlockGained => past with { BlockArriving = past.BlockArriving + line.BlockChange },
                ReceiptEvent.BlockCleared => past.WithBlockCleared(-line.BlockChange),
                _ => past,
            };
        }

        return new Trail(
            Lines.Add(line with { Overkill = overkill }),
            past,
            HashCode.Combine(hash, SameThing.Rule.GetHashCode(line), line.HpChange, line.BlockChange, aftermath)
        );
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as Trail);
    }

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

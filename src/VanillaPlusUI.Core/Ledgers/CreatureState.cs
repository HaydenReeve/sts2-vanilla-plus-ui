using System;
using System.Collections.Immutable;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     One creature's HP, block, and power amounts at a point in the forecast, and the ways it can
///     have come to them.
/// </summary>
/// <remarks>
///     Two states are equal when the round can only go on the same way from both, so
///     <see cref="Histories"/> and <see cref="DeathBeforeActingChance"/> don't count towards equality.
/// </remarks>
/// <param name="Id">The creature's identifier.</param>
/// <param name="Side">The side the creature fights on.</param>
/// <param name="Hp">Current HP.</param>
/// <param name="MaxHp">
///     Maximum HP, which the display draws the bar against.
/// </param>
/// <param name="Block">Current block.</param>
/// <param name="OwnerId">
///     The player that owns this summon, or <see langword="null"/> for a creature with no owner.
/// </param>
public sealed record CreatureState
    (CreatureId Id, Side Side, int Hp, int MaxHp, int Block = 0, CreatureId? OwnerId = null)
{
    private static readonly ImmutableSortedDictionary<string, int> none
        = ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal);

    private static readonly ImmutableArray<History> untouched = [new([], 0, default(Aftermath), 1d)];

    /// <summary>
    ///     Power amounts keyed by the adapter's power identifier, in ordinal order.
    /// </summary>
    public ImmutableSortedDictionary<string, int> Powers { get; private init; } = none;

    /// <summary>
    ///     The amounts of the powers that the game has taken away since the step began. It lists what acts
    ///     before the first of them does, so a power that goes partway through still has its turn.
    /// </summary>
    public ImmutableSortedDictionary<string, int> Removed { get; internal init; } = none;

    /// <summary>
    ///     What the creature does in place of the move it planned, in the adapter's terms, or
    ///     <see langword="null"/> while it still means to do that.
    /// </summary>
    public object? NewMove { get; internal init; }

    /// <summary>
    ///     The orbs of a player, or <see langword="null"/> for a creature that can't hold any.
    /// </summary>
    public OrbRow? Orbs { get; init; }

    /// <summary>
    ///     The likeliest ways the creature can have come to this state.
    /// </summary>
    internal ImmutableArray<History> Histories { get; init; } = untouched;

    /// <summary>
    ///     The chance, within this branch, that the creature was dead when its turn came in the enemies'
    ///     actions.
    /// </summary>
    internal double DeathBeforeActingChance { get; init; }

    /// <summary>
    ///     Whether the creature has left the fight without dying.
    /// </summary>
    public bool HasLeft { get; internal init; }

    /// <summary>
    ///     Whether the creature has HP left and is still in the fight.
    /// </summary>
    public bool IsAlive => Hp > 0 && !HasLeft;

    /// <summary>
    ///     The HP a dead creature would have by now, had nothing been able to kill it.
    /// </summary>
    internal int HpHadItStood => Histories[0].Aftermath.Hp;

    /// <inheritdoc/>
    public bool Equals(CreatureState? other)
    {
        if (ReferenceEquals(this, other))
            return true;

        return other is not null
            && Id == other.Id
            && Side == other.Side
            && Hp == other.Hp
            && MaxHp == other.MaxHp
            && Block == other.Block
            && OwnerId == other.OwnerId
            && HasLeft == other.HasLeft
            && Equals(NewMove, other.NewMove)
            && Equals(Orbs, other.Orbs)
            && Has(other.Powers, Powers)
            && Has(other.Removed, Removed);
    }

    /// <summary>
    ///     Returns the amount of a power, or zero when the creature lacks it.
    /// </summary>
    public int PowerAmount(string powerId)
    {
        return Powers.GetValueOrDefault(powerId);
    }

    /// <summary>
    ///     Returns this creature with a power changed by <paramref name="delta"/>, removed at zero.
    /// </summary>
    public CreatureState WithPowerDelta(string powerId, int delta)
    {
        int amount = PowerAmount(powerId) + delta;
        return this with { Powers = amount == 0 ? Powers.Remove(powerId) : Powers.SetItem(powerId, amount) };
    }

    /// <summary>
    ///     Returns this creature with <paramref name="amount"/> HP lost to <paramref name="source"/>.
    /// </summary>
    internal CreatureState WithHpLost(int amount, string? source)
    {
        return this with
        {
            Hp = Hp - amount,
            Histories = ImmutableArray.CreateRange(
                Histories,
                static (history, loss) => history.WithHpLost(loss.amount, loss.source),
                (amount, source)
            ),
        };
    }

    /// <summary>
    ///     Returns this dead creature after <paramref name="lost"/> more HP it no longer has. See
    ///     <see cref="Aftermath.After"/>.
    /// </summary>
    internal CreatureState WithAftermath(int lost, int above = 0)
    {
        return WithHistories(h => h with { Aftermath = h.Aftermath.After(lost, above) });
    }

    /// <summary>
    ///     Returns this creature with <paramref name="change"/> applied to each of its histories.
    /// </summary>
    internal CreatureState WithHistories(Func<History, History> change)
    {
        return this with { Histories = ImmutableArray.CreateRange(Histories, change) };
    }

    /// <summary>
    ///     Returns this creature with nothing recorded of how it came to its state.
    /// </summary>
    internal CreatureState WithoutPast()
    {
        return this with { Histories = untouched, DeathBeforeActingChance = 0d };
    }

    /// <summary>
    ///     Returns this creature with the past of <paramref name="other"/>, an equal state, merged into
    ///     its own. <paramref name="share"/> is the part of the merged chance that comes from
    ///     <paramref name="other"/>.
    /// </summary>
    internal CreatureState MergedWith(CreatureState other, double share)
    {
        ImmutableArray<History> histories = History.Merge(Histories, other.Histories, share);
        double death = DeathBeforeActingChance + ((other.DeathBeforeActingChance - DeathBeforeActingChance) * share);

        // Most merged branches differ in other creatures only, and leave this one as it is.
        return histories == Histories && death.Equals(DeathBeforeActingChance)
            ? this
            : this with { Histories = histories, DeathBeforeActingChance = death };
    }

    // Merging compares powers often, so these avoid the allocations LINQ would make.
    private static bool Has(ImmutableSortedDictionary<string, int> others, ImmutableSortedDictionary<string, int> mine)
    {
        if (ReferenceEquals(mine, others))
            return true;

        if (mine.Count != others.Count)
            return false;

        foreach ((string key, int value) in mine)
        {
            if (others.GetValueOrDefault(key) != value)
                return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Id);
        hash.Add(Hp);
        hash.Add(Block);

        foreach ((string key, int value) in Powers)
        {
            hash.Add(key, StringComparer.Ordinal);
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}

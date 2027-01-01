using VanillaPlusUI.Core.Damage;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     A change the forecast applied to a creature, which reactive readers can respond to.
/// </summary>
public abstract record LedgerEvent(CreatureId Creature)
{
    /// <summary>
    ///     Whether the change answers another, and so happens inside the command that made that one.
    /// </summary>
    public bool IsAnswer { get; init; }
}

/// <summary>The creature lost HP.</summary>
public sealed record HpLost(CreatureId Creature, int Amount) : LedgerEvent(Creature)
{
    /// <summary>
    ///     The damage that was left once the creature had no HP.
    /// </summary>
    public int Overkill { get; init; }
}

/// <summary>
///     The creature's HP reached zero. Something can still bring it back, unless the death is
///     <paramref name="Forced"/>.
/// </summary>
public sealed record Died(CreatureId Creature, bool Forced = false) : LedgerEvent(Creature);

/// <summary>
///     The creature gained block. <paramref name="Shared"/> marks block that Beacon of Hope passed on.
/// </summary>
public sealed record BlockGained(CreatureId Creature, int Amount, bool Shared = false) : LedgerEvent(Creature)
{
    /// <summary>
    ///     What gave the block, named as in <see cref="HpLoss.Source"/>.
    /// </summary>
    public string? Source { get; init; }
}

/// <summary>
///     The creature was healed for <paramref name="Amount"/>, whether or not it had room for that
///     much. <paramref name="Revived"/> says that this brought it back.
/// </summary>
public sealed record Healed(CreatureId Creature, int Amount, bool Revived) : LedgerEvent(Creature);

/// <summary>
///     A hit aimed at the creature landed, whether or not it cost any HP. <paramref name="Blocked"/>
///     is the damage block took, and <paramref name="HpLost"/> is what the creature itself lost.
/// </summary>
public sealed record HitLanded(CreatureId Creature, CreatureId? Dealer, DamageFlags Flags, int Blocked, int HpLost)
    : LedgerEvent(Creature)
{
    /// <summary>
    ///     What dealt the hit, named as in <see cref="HpLoss.Source"/>.
    /// </summary>
    public string? Source { get; init; }

    /// <summary>
    ///     Whether the game counts the hit as fully blocked. A hit for nothing on a creature without block
    ///     isn't.
    /// </summary>
    public bool WasBlocked { get; init; }

    /// <summary>
    ///     Whether what answers the hit ahead of the next creature has already done so.
    /// </summary>
    public bool IsAnsweredAhead { get; init; }

    /// <summary>
    ///     Whether this is a part of a hit that a mod took over, so the mod's hand in it is counted.
    /// </summary>
    public bool IsPart { get; init; }

    /// <summary>
    ///     Whether the game counts the hit as an attack, which Strength raises and Thorns answers.
    /// </summary>
    public bool IsPoweredAttack => Flags.HasFlag(DamageFlags.Move) && !Flags.HasFlag(DamageFlags.Unpowered);
}

/// <summary>
///     A power changed the HP a hit took after the unblocked damage found its receiver, as when Buffer
///     cancels a hit. The event belongs to the power's owner.
/// </summary>
public sealed record HpLossModified(CreatureId Creature, string PowerId) : LedgerEvent(Creature);

/// <summary>
///     A power's amount changed by <paramref name="Delta"/>. <paramref name="Applier"/> is who changed
///     it, if the game names anyone, and <paramref name="Removed"/> says that the game took the whole
///     power away, which nothing answers.
/// </summary>
public sealed record PowerChanged
    (CreatureId Creature, string PowerId, int Delta, CreatureId? Applier = null, bool Removed = false)
    : LedgerEvent(Creature);

using VanillaPlusUI.Core.Damage;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     A change the forecast applied to a creature, which reactive readers can respond to.
/// </summary>
public abstract record LedgerEvent(CreatureId Creature);

/// <summary>The creature lost HP.</summary>
// Dealer is part of the event shape; a later change reads it.
// ReSharper disable once NotAccessedPositionalProperty.Global
public sealed record HpLost(CreatureId Creature, int Amount, CreatureId? Dealer) : LedgerEvent(Creature);

/// <summary>
///     The creature's HP reached zero. Something can still bring it back, unless the death is
///     <paramref name="Forced"/>.
/// </summary>
public sealed record Died(CreatureId Creature, bool Forced = false) : LedgerEvent(Creature);

/// <summary>
///     The creature gained block. <paramref name="Shared"/> marks block that Beacon of Hope passed on.
/// </summary>
public sealed record BlockGained(CreatureId Creature, int Amount, bool Shared = false) : LedgerEvent(Creature);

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
    ///     Whether the game counts the hit as an attack, which Strength raises and Thorns answers.
    /// </summary>
    public bool IsPoweredAttack => Flags.HasFlag(DamageFlags.Move) && !Flags.HasFlag(DamageFlags.Unpowered);
}

/// <summary>
///     The creature lost block to damage or to clearing.
/// </summary>
// Amount is part of the event shape; a later change reads it.
// ReSharper disable once NotAccessedPositionalProperty.Global
public sealed record BlockLost(CreatureId Creature, int Amount) : LedgerEvent(Creature);

/// <summary>
///     A power changed the HP a hit took after the unblocked damage found its receiver, as when Buffer
///     cancels a hit. The event belongs to the power's owner.
/// </summary>
public sealed record HpLossModified(CreatureId Creature, string PowerId) : LedgerEvent(Creature);

/// <summary>A power's amount changed.</summary>
// PowerId and Delta are part of the event shape; a later change reads them.
// ReSharper disable NotAccessedPositionalProperty.Global
public sealed record PowerChanged(CreatureId Creature, string PowerId, int Delta) : LedgerEvent(Creature);
// ReSharper restore NotAccessedPositionalProperty.Global

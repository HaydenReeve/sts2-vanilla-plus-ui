using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     One of the game's commands for orbs, as the code of a card, a power, or a relic gives it. The set
///     is closed, because <see cref="OrbEffects"/> plays each one out itself.
/// </summary>
/// <param name="Owner">The player whose orbs change.</param>
public abstract record OrbCommand(CreatureId Owner);

/// <summary>
///     The player channels a new orb. A full row evokes its first one to make room.
/// </summary>
/// <param name="Owner">The player.</param>
/// <param name="Kind">
///     The kind of orb, in the adapter's terms.
/// </param>
public sealed record ChannelOrb(CreatureId Owner, object Kind) : OrbCommand(Owner);

/// <summary>
///     The player evokes the first orb of the row, or the <paramref name="Last"/>.
///     <paramref name="Removes"/> says whether it leaves the row.
/// </summary>
public sealed record EvokeOrb(CreatureId Owner, bool Last, bool Removes) : OrbCommand(Owner);

/// <summary>
///     The passive of one orb triggers.
/// </summary>
/// <param name="Owner">The player who holds it.</param>
/// <param name="Model">
///     The orb. See <see cref="Orb.Model"/>.
/// </param>
/// <param name="Target">
///     Whom it hits, or <see langword="null"/> to let it pick.
/// </param>
/// <param name="CanRepeat">
///     Whether something may make it trigger more than once, as at the end of the turn.
/// </param>
public sealed record TriggerOrb(CreatureId Owner, object Model, CreatureId? Target, bool CanRepeat) : OrbCommand(Owner);

/// <summary>
///     The player gets <paramref name="Amount"/> more slots, or loses some below zero.
/// </summary>
public sealed record ChangeOrbSlots(CreatureId Owner, int Amount) : OrbCommand(Owner);

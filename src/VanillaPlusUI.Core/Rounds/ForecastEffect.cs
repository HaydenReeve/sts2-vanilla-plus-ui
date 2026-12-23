using System;
using System.Collections.Generic;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     One change a reader forecasts. The runner applies effects to every branch of the forecast in
///     order. Readers compose these effects; the set is closed, because the runner applies each one
///     itself.
/// </summary>
public abstract record ForecastEffect
{
    private protected ForecastEffect() { }
}

/// <summary>
///     One hit of damage, resolved through the game's damage stages.
/// </summary>
public sealed record Hit(DamageRequest Request) : ForecastEffect;

/// <summary>
///     The target gains block from <paramref name="Source"/>, which names it as
///     <see cref="HpLoss.Source"/> does. The reader has already applied the game's block modifiers.
///     <paramref name="Shared"/> marks block that Beacon of Hope passes on, which sets off no Beacon
///     of its own.
/// </summary>
public sealed record GainBlock(CreatureId Target, int Amount, bool Shared = false, string? Source = null)
    : ForecastEffect
{
    /// <summary>
    ///     The block before the game's block modifiers, or <see langword="null"/> when the reader doesn't
    ///     say.
    /// </summary>
    public decimal? Unmodified { get; init; }
}

/// <summary>
///     The target regains HP, up to its maximum. The breakdown counts it as a loss below zero, so the
///     amounts still sum to the HP lost.
/// </summary>
public sealed record Heal(CreatureId Target, int Amount, string? Source = null) : ForecastEffect;

/// <summary>
///     The target's block clears, down to <paramref name="Keep"/>.
/// </summary>
public sealed record ClearBlock(CreatureId Target, int Keep = 0) : ForecastEffect;

/// <summary>
///     The amount of one of the target's powers changes.
/// </summary>
public sealed record ChangePower(CreatureId Target, string PowerId, int Delta) : ForecastEffect;

/// <summary>
///     The target dies outright, as with Doom, and loses all its HP to <see cref="Source"/>. See
///     <see cref="HpLoss.Source"/>.
/// </summary>
public sealed record Kill(CreatureId Target, string? Source = null) : ForecastEffect;

/// <summary>
///     An effect that reads the branch's state when it applies, such as the second hit of an attack
///     that depends on what the first hit did.
/// </summary>
public sealed record Deferred(Func<Ledger, IReadOnlyList<ForecastEffect>> Resolve) : ForecastEffect;

/// <summary>
///     The game picks one creature at random from <see cref="Candidates"/>, each equally likely, and
///     applies <see cref="Then"/> to it. The candidates are read from each branch's own state when the
///     choice applies.
/// </summary>
public sealed record RandomChoice
    (Func<Ledger, IReadOnlyList<CreatureId>> Candidates, Func<CreatureId, IReadOnlyList<ForecastEffect>> Then)
    : ForecastEffect;

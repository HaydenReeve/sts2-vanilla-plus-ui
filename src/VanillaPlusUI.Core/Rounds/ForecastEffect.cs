using System;
using System.Collections.Generic;
using System.Linq;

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
///     One hit of damage, resolved through the game's damage stages. A hit can land on several
///     creatures at once. Most of what answers it waits until it has landed on them all. See
///     <see cref="IReactiveReader.ReactAhead"/>.
/// </summary>
public sealed record Hit(IReadOnlyList<DamageRequest> Requests) : ForecastEffect
{
    /// <summary>
    ///     What the same hit has done to the creatures before these, which is still to be answered.
    /// </summary>
    internal IReadOnlyList<LedgerEvent> Earlier { get; init; } = [];

    /// <summary>
    ///     The state before something answered the first of these ahead, if anything did. The game works
    ///     out the damage from that.
    /// </summary>
    internal Ledger? Unanswered { get; init; }

    /// <summary>Creates a hit on one creature.</summary>
    public Hit(DamageRequest request) : this([request]) { }

    /// <inheritdoc/>
    public bool Equals(Hit? other)
    {
        return other is not null
            && Equals(Unanswered, other.Unanswered)
            && Requests.SequenceEqual(other.Requests)
            && Earlier.SequenceEqual(other.Earlier);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return Requests.Count;
    }
}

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
///     amounts still sum to the HP lost. <paramref name="Revives"/> says whether it reaches the dead.
/// </summary>
public sealed record Heal(CreatureId Target, int Amount, string? Source = null, bool Revives = false) : ForecastEffect;

/// <summary>
///     The target's block clears, down to <paramref name="Keep"/>.
/// </summary>
public sealed record ClearBlock(CreatureId Target, int Keep = 0) : ForecastEffect;

/// <summary>
///     The amount of one of the target's powers changes.
/// </summary>
public sealed record ChangePower(CreatureId Target, string PowerId, int Delta) : ForecastEffect
{
    /// <summary>
    ///     Who applies the change, or <see langword="null"/> when the game names nobody.
    /// </summary>
    public CreatureId? Applier { get; init; }

    /// <summary>
    ///     Whether the game takes the whole power away, which nothing answers.
    /// </summary>
    public bool Removes { get; init; }
}

/// <summary>
///     The target's maximum HP rises, and its HP with it. The breakdown counts the HP as a loss below
///     zero to <see cref="Source"/>, so the amounts still sum to the HP lost.
/// </summary>
public sealed record GainMaxHp(CreatureId Target, int Amount, string? Source = null) : ForecastEffect;

/// <summary>
///     The target dies outright, as with Doom, and loses all its HP to <see cref="Source"/>. See
///     <see cref="HpLoss.Source"/>. Nothing can prevent a <paramref name="Forced"/> death. The target
///     would have lived on more HP than <paramref name="Above"/>, or on none when that is
///     <see langword="null"/>.
/// </summary>
public sealed record Kill(CreatureId Target, string? Source = null, bool Forced = false, int? Above = null)
    : ForecastEffect;

/// <summary>
///     An effect that kills, such as Doom, comes due, and leaves the target alive. It would have
///     killed it on <paramref name="Amount"/> HP or less. The target doesn't change, and the receipt
///     has it.
/// </summary>
public sealed record Spare(CreatureId Target, string Source, int Amount) : ForecastEffect;

/// <summary>
///     The target does something else in place of the move it planned, as when it is stunned.
/// </summary>
/// <param name="Target">The enemy.</param>
/// <param name="Move">
///     What it does instead, in the adapter's terms. Two equal ones do the same.
/// </param>
public sealed record ReplaceMove(CreatureId Target, object Move) : ForecastEffect;

/// <summary>
///     The orbs of the target, or its slots, become <paramref name="Orbs"/>.
/// </summary>
public sealed record ChangeOrbs(CreatureId Target, OrbRow Orbs) : ForecastEffect;

/// <summary>
///     Another enemy joins the fight. It takes no turn before the forecast ends, but it can draw a
///     random hit away from the others, so the forecast leaves out <see cref="Source"/> for whoever
///     could take one.
/// </summary>
public sealed record Join(string Source) : ForecastEffect;

/// <summary>
///     The target leaves the fight with the HP it has, and nothing reaches it any more.
/// </summary>
public sealed record Leave(CreatureId Target) : ForecastEffect;

/// <summary>
///     The target's maximum HP becomes <paramref name="Amount"/>, dead or not, and its HP goes no
///     higher than that.
/// </summary>
public sealed record SetMaxHp(CreatureId Target, int Amount) : ForecastEffect;

/// <summary>
///     Something happens here that the forecast leaves out, and the target's number may be wrong for
///     it. The run goes on, and names <see cref="Source"/> in
///     <see cref="Odds.CreatureForecast.NotPreviewed"/>.
/// </summary>
public sealed record LeaveOut(CreatureId Target, string Source) : ForecastEffect;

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

/// <summary>
///     Something plays a card by itself, and <paramref name="Effects"/> are what the card does. They
///     happen on the terms of <see cref="RoundStep.CardPlay"/>, and <paramref name="Reactors"/> answer
///     them in place of the run's own. Every creature is in doubt where nobody can work out the card,
///     or where one is in doubt already, because the card may go by that one. The run goes on either
///     way.
/// </summary>
public sealed record AutoPlay
    (string Source, IReadOnlyList<ForecastEffect> Effects, IReadOnlyList<IReactiveReader> Reactors) : ForecastEffect;

/// <summary>
///     A hit that killed a player is answered as if they had stood, with all of its damage, for what
///     keeps count of the damage they take.
/// </summary>
internal sealed record Outlived(HitLanded Hit) : ForecastEffect;

/// <summary>
///     Something happens here that the forecast can't work out, so the run ends with no result.
/// </summary>
/// <param name="Source">
///     The adapter's identifier for the card or the power behind it, which the display can name.
/// </param>
public sealed record NotPreviewed(string Source) : ForecastEffect;

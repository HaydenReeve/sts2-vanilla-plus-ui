using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     What orbs ask of the game, which the adapter supplies from the game's own hooks. Each answer reads
///     the state from the ledger it is given and doesn't change anything.
/// </summary>
public interface IOrbStages
{
    /// <summary>
    ///     Applies everything that changes the value of <paramref name="orb"/>, such as Focus.
    /// </summary>
    decimal ModifyValue(Orb orb, decimal amount, Ledger ledger);

    /// <summary>
    ///     Returns how many times the passive of <paramref name="orb"/> triggers at once, or
    ///     <see langword="null"/> when that can't be worked out.
    /// </summary>
    int? TriggersOf(Orb orb, RoundStep step, Ledger ledger);

    /// <summary>
    ///     Returns a new orb of <paramref name="kind"/> for <paramref name="owner"/>, whose
    ///     <paramref name="row"/> it isn't in yet, or <see langword="null"/> when nobody can say what it
    ///     does.
    /// </summary>
    Orb? Make(CreatureId owner, object kind, OrbRow row);

    /// <summary>
    ///     Returns what answers that <paramref name="owner"/> has channelled <paramref name="orb"/>.
    /// </summary>
    IEnumerable<ForecastEffect> AfterChannelled(CreatureId owner, Orb orb, RoundStep step, Ledger ledger);

    /// <summary>
    ///     Returns what answers that <paramref name="orb"/> was evoked on <paramref name="targets"/>.
    /// </summary>
    IEnumerable<ForecastEffect> AfterEvoked(
        Orb orb,
        IReadOnlyList<CreatureId> targets,
        RoundStep step,
        Ledger ledger
    );

    /// <summary>
    ///     Returns what stands for something that nobody can read, which <paramref name="cause"/> does. It
    ///     is an <see cref="Orb"/>, a kind that <see cref="Make"/> gets, or an <see cref="OrbCommand"/>.
    /// </summary>
    IReadOnlyList<ForecastEffect> Unread(object cause, RoundStep step, Ledger ledger);
}

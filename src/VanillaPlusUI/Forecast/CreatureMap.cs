using System;
using System.Collections.Generic;

using MegaCrit.Sts2.Core.Entities.Creatures;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Maps the forecast's creature identifiers to the game's creatures for one combat.
/// </summary>
internal sealed class CreatureMap
{
    private readonly Dictionary<CreatureId, Creature> creatures = new();

    /// <summary>
    ///     The creature that <paramref name="id"/> names.
    /// </summary>
    public Creature this[CreatureId id] => creatures[id];

    /// <summary>
    ///     Creates a map of <paramref name="creatures"/>.
    /// </summary>
    public CreatureMap(IEnumerable<Creature> creatures)
    {
        foreach (Creature creature in creatures)
            this.creatures[IdOf(creature)] = creature;
    }

    /// <summary>
    ///     Returns a creature's identifier, which the game assigns once per combat and never reuses.
    /// </summary>
    public static CreatureId IdOf(Creature creature)
    {
        return TryIdOf(creature) ?? throw new InvalidOperationException("The creature has no combat identifier.");
    }

    /// <summary>
    ///     Returns a creature's identifier, or <see langword="null"/> when it is outside a combat.
    /// </summary>
    public static CreatureId? TryIdOf(Creature? creature)
    {
        return creature?.CombatId is
            { } id
            ? new CreatureId((int)id)
            : null;
    }
}

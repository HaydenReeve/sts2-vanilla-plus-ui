using System;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;

using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Any of the players in the fight.
/// </summary>
internal sealed record AnyPlayer() : AnyOf(typeof(Player))
{
    /// <inheritdoc/>
    public override bool MayBe(object other)
    {
        return other is Player or Stub;
    }
}

/// <summary>
///     Any model of <paramref name="Kind"/>, such as a power or a card, that belongs to a creature on one
///     <paramref name="Side"/> of the fight.
/// </summary>
internal sealed record AnyModel(Type Kind, CombatSide Side) : AnyOf((Type?)null)
{
    /// <inheritdoc/>
    public override bool MayBe(object other)
    {
        return other is Stub || Kind.IsInstanceOfType(other);
    }
}

/// <summary>
///     Any of the creatures on one <paramref name="Side"/> of the fight.
/// </summary>
internal sealed record AnyCreature(CombatSide Side) : AnyOf(typeof(Creature))
{
    /// <inheritdoc/>
    public override bool MayBe(object other)
    {
        return SideOf(other) is not
                { } side
            || side == Side;
    }

    /// <summary>
    ///     Returns the side that <paramref name="value"/>, a creature or a number of them, is on, or
    ///     <see langword="null"/> when that isn't sure.
    /// </summary>
    public static CombatSide? SideOf(object? value)
    {
        return value switch
        {
            AnyCreature any => any.Side,
            Creature creature => creature.Side,
            Crowd
            {
                Each: AnyCreature each,
            } => each.Side,
            _ => null,
        };
    }
}

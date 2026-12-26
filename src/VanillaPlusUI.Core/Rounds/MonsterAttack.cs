using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     One attack in a monster's move, as an intent describes it: <see cref="Damage"/> before any
///     modifier, dealt <see cref="Repeats"/> times.
/// </summary>
public sealed record MonsterAttack(decimal Damage, int Repeats)
{
    /// <summary>
    ///     Returns the hits <paramref name="attacker"/> deals this round. The intents shown over a monster
    ///     decide them, because another mod can change what a monster does without changing the move it
    ///     planned, and has only the shown intents to tell the player with. The planned move counts while
    ///     nothing is shown. An intent that isn't an attack is <see langword="null"/>.
    /// </summary>
    /// <param name="attacker">The monster.</param>
    /// <param name="shown">Every intent shown over the monster.</param>
    /// <param name="planned">
    ///     Every intent of the move the monster planned.
    /// </param>
    /// <param name="canBeHit">Whether an attack hits this creature.</param>
    public static IEnumerable<ForecastEffect> Hits(
        CreatureId attacker,
        IReadOnlyList<MonsterAttack?> shown,
        IReadOnlyList<MonsterAttack?> planned,
        Func<CreatureState, bool> canBeHit
    )
    {
        return (shown.Count > 0 ? shown : planned)
            .OfType<MonsterAttack>()
            .SelectMany(attack => Enumerable.Repeat(attack.Hit(attacker, canBeHit), attack.Repeats));
    }

    private Deferred Hit(CreatureId attacker, Func<CreatureState, bool> canBeHit)
    {
        return new Deferred(state => state[attacker].IsAlive
            ?
            [
                new Hit(
                    state
                        .Creatures.Where(canBeHit)
                        .Select(p => new DamageRequest(p.Id, Damage, attacker, DamageFlags.Move, HpLoss.ATTACK))
                        .ToList()
                ),
            ]
            : []
        );
    }
}

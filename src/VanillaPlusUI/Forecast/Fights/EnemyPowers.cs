using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Says which powers don't matter to the players while an enemy has them, as long as it lives.
/// </summary>
internal static class EnemyPowers
{
    /// <summary>
    ///     The hooks in which a power can do something, where <see cref="EffectReach"/> says to whom.
    /// </summary>
    private static readonly IReadOnlyCollection<string> acting =
    [
        .. new[] { typeof(AbstractModel), typeof(PowerModel) }
            .SelectMany(t => t.GetMethods())
            .Where(m => m.IsVirtual && m.ReturnType == typeof(Task))
            .Select(m => m.Name)
            .Distinct(),
    ];

    /// <summary>
    ///     What gives a power, such as Strength for each hit, that can change what its owner does next.
    /// </summary>
    private static readonly OverrideFinder givers = new(
        typeof(AbstractModel).Assembly,
        acting,
        m => m.DeclaringType == typeof(PowerCmd) && m.Name == nameof(PowerCmd.Apply)
    );

    /// <summary>
    ///     What can kill, stun, or chase off an enemy, in any hook or in one that runs before a turn ends.
    /// </summary>
    private static readonly (OverrideFinder AtAnyTime, OverrideFinder Early) stopping = (
        new OverrideFinder(typeof(AbstractModel).Assembly, acting, Stops),
        new OverrideFinder(
            typeof(AbstractModel).Assembly,
            acting.Where(h => !h.Contains("TurnEnd", StringComparison.Ordinal)),
            Stops
        ));

    /// <summary>
    ///     The questions that each of the game's own powers only answers for the creature that has it, and
    ///     that don't change anything it does to others.
    /// </summary>
    private static readonly HashSet<string> own =
    [
        nameof(AbstractModel.ModifyHpLostBeforeOsty), nameof(AbstractModel.ModifyHpLostBeforeOstyLate),
        nameof(AbstractModel.ModifyHpLostAfterOsty), nameof(AbstractModel.ModifyHpLostAfterOstyLate),
        nameof(AbstractModel.ShouldClearBlock),
    ];

    /// <summary>
    ///     Whether a power of <paramref name="type"/> on an enemy leaves everyone else as they would have
    ///     been.
    /// </summary>
    public static bool KeepToTheirOwner(Type type)
    {
        return !EffectReach.Of(type, acting).Foes
            && !givers.Matches(type)
            && ModelCode
                .HooksOf(type)
                .All(h => h.ReturnType == typeof(Task)
                    || (own.Contains(h.Name) && type.Assembly == typeof(AbstractModel).Assembly)
                );
    }

    /// <summary>
    ///     Whether a power of <paramref name="type"/> may keep an enemy that has it from its move, as
    ///     Poison does when it kills. Whoever the move would have hit then loses nothing. What waits for
    ///     the end of a turn comes after the move when the enemy gets the power in its own turn,
    ///     <paramref name="isTheirTurn"/>, and the game's own powers only wait for that turn.
    /// </summary>
    public static bool MayStopTheMove(Type type, bool isTheirTurn)
    {
        return (isTheirTurn || type.Assembly == typeof(AbstractModel).Assembly ? stopping.Early : stopping.AtAnyTime)
            .Matches(type);
    }

    private static bool Stops(MethodBase method)
    {
        return (method.DeclaringType == typeof(CreatureCmd)
                && method.Name is nameof(CreatureCmd.Damage) or nameof(CreatureCmd.Kill)
                    or nameof(CreatureCmd.LoseMaxHp)
                    or nameof(CreatureCmd.SetCurrentHp) or nameof(CreatureCmd.SetMaxAndCurrentHp)
                    or nameof(CreatureCmd.Stun) or nameof(CreatureCmd.Escape))
            || method.Name == nameof(MonsterModel.SetMoveImmediate);
    }
}

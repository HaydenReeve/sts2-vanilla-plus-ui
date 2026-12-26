using System;
using System.Collections.Generic;
using System.Linq;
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
    ///     been. After the enemies' turn, which <paramref name="isAfter"/> says, one that changes their hits
    ///     has none left to change.
    /// </summary>
    public static bool KeepToTheirOwner(Type type, bool isAfter)
    {
        return !EffectReach.Of(type, acting).Foes
            && (isAfter
                || (!givers.Matches(type)
                    && ModelCode
                        .HooksOf(type)
                        .All(h => h.ReturnType == typeof(Task)
                            || (own.Contains(h.Name) && type.Assembly == typeof(AbstractModel).Assembly)
                        )));
    }
}

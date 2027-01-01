using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     A living enemy that the code picked at random once it had taken <paramref name="Steps"/> steps. Only
///     the very next step can reach it, because the forecast picks anew for each step.
/// </summary>
internal sealed record PickedEnemy(int Steps) : AnyOf(typeof(Creature))
{
    /// <inheritdoc/>
    public override bool MayBe(object other)
    {
        return AnyCreature.SideOf(other) is null or CombatSide.Enemy;
    }
}

using System.Collections.Generic;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Tells what each of the game's modifiers does to an amount, in the order the game applies them,
///     which the adapter reads from the game's own hooks. The arguments are those of the same stage in
///     <see cref="IDamageStages"/>.
/// </summary>
public interface IModifierReader
{
    /// <summary>
    ///     Returns the modifiers that change a hit's damage before block.
    /// </summary>
    IReadOnlyList<Modifier> OfDamage(DamageRequest request, Ledger ledger);

    /// <summary>
    ///     Returns the modifiers that change the HP lost at <paramref name="phase"/>.
    /// </summary>
    IReadOnlyList<Modifier> OfHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger
    );

    /// <summary>
    ///     Returns the modifiers that change block no card gives.
    /// </summary>
    IReadOnlyList<Modifier> OfBlock(CreatureId target, decimal amount, Ledger ledger);
}

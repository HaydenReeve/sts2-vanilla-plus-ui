using CombatForecast.Core.Ledgers;

namespace CombatForecast.Core.Damage
{
    /// <summary>
    /// The game's damage modifiers and redirects, which the adapter supplies from the game's own hooks.
    /// Each stage reads the creatures' state from the ledger it is given and changes nothing.
    /// </summary>
    public interface IDamageStages
    {
        /// <summary>Applies every damage modifier, such as Strength, Weak, Vulnerable, and caps, to a hit.</summary>
        decimal ModifyDamage(DamageRequest request, Ledger ledger);

        /// <summary>Returns the creature that absorbs the hit ahead of block, or <see langword="null"/> when none does.</summary>
        CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger);

        /// <summary>Returns the creature that takes the hit's unblocked damage.</summary>
        CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger);

        /// <summary>Applies the modifiers that change HP lost at <paramref name="phase"/>, such as Slippery and Intangible.</summary>
        decimal ModifyHpLost(DamageRequest request, CreatureId receiver, decimal amount, HpLossPhase phase, Ledger ledger);
    }
}

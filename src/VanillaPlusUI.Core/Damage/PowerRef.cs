using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Damage
{
    /// <summary>
    /// One power on one creature, such as the Buffer that cancelled a hit.
    /// </summary>
    /// <param name="Owner">The creature that holds the power.</param>
    /// <param name="PowerId">The adapter's power identifier.</param>
    public readonly record struct PowerRef(CreatureId Owner, string PowerId);
}

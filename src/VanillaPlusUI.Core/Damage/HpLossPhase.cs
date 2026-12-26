namespace VanillaPlusUI.Core.Damage;

/// <summary>
///     The points in a hit where the game lets modifiers change the HP lost.
/// </summary>
public enum HpLossPhase
{
    /// <summary>
    ///     Before a summon in front of the target absorbs the hit, ahead of block.
    /// </summary>
    BeforePreBlockRedirect,

    /// <summary>
    ///     After block, before a summon behind the target takes the unblocked damage.
    /// </summary>
    BeforeUnblockedRedirect,

    /// <summary>
    ///     After the unblocked damage has found the creature that takes it.
    /// </summary>
    AfterUnblockedRedirect,
}

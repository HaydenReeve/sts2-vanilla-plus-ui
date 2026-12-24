using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Cards;

/// <summary>Whom one step of a card reaches.</summary>
public abstract record CardTarget
{
    /// <summary>Every living enemy.</summary>
    public static CardTarget EveryEnemy { get; } = new Group();

    /// <summary>
    ///     A living enemy picked at random for each hit.
    /// </summary>
    public static CardTarget RandomEnemy { get; } = new Pick();

    private CardTarget() { }

    /// <summary>One creature, dead or alive.</summary>
    public static implicit operator CardTarget(CreatureId id)
    {
        return new One(id);
    }

    /// <summary>The target a creature's id stands for.</summary>
    public sealed record One(CreatureId Id) : CardTarget;

    private sealed record Group : CardTarget;

    private sealed record Pick : CardTarget;
}

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Core.Cards;

/// <summary>
///     One thing a card does when it is played, before any modifier applies. The set is closed,
///     because <see cref="CardReader"/> turns each one into effects itself.
/// </summary>
/// <param name="Target">Whom the step reaches.</param>
public abstract record CardStep(CardTarget Target)
{
    /// <summary>
    ///     Whether the card itself does this, and not something that answers it, such as Kunai. Modifiers
    ///     that look at the card only see it when it does.
    /// </summary>
    public bool FromCard { get; init; } = true;
}

/// <summary>
///     The card deals <paramref name="Amount"/> damage <paramref name="Hits"/> times.
/// </summary>
/// <param name="Target">Whom each hit reaches.</param>
/// <param name="Amount">The damage of each hit.</param>
/// <param name="Hits">How many times the card hits.</param>
/// <param name="Flags">How block and modifiers treat the hits.</param>
public sealed record CardDamage
    (CardTarget Target, decimal Amount, int Hits = 1, DamageFlags Flags = DamageFlags.Move) : CardStep(Target)
{
    /// <summary>
    ///     Who deals the damage, or <see langword="null"/> for the player who plays the card.
    /// </summary>
    public CreatureId? Dealer { get; init; }

    /// <summary>
    ///     What hurts the target when nobody deals the damage, such as a rule of the run that answers the
    ///     card, or <see langword="null"/> when somebody does. See <see cref="HpLoss.Source"/>.
    /// </summary>
    public string? Source { get; init; }
}

/// <summary>
///     The card gives <paramref name="Amount"/> block.
/// </summary>
/// <param name="Target">Who gains the block.</param>
/// <param name="Amount">The block gained.</param>
/// <param name="Flags">How modifiers treat the block.</param>
public sealed record CardBlock
    (CardTarget Target, decimal Amount, DamageFlags Flags = DamageFlags.Move) : CardStep(Target);

/// <summary>
///     The card applies <paramref name="Amount"/> of a power.
/// </summary>
/// <param name="Target">Who gains the power.</param>
/// <param name="PowerId">The adapter's power identifier.</param>
/// <param name="Amount">
///     The amount applied, which is negative when it takes some away.
/// </param>
public sealed record CardPower(CardTarget Target, string PowerId, int Amount) : CardStep(Target)
{
    /// <inheritdoc cref="ChangePower.Applier"/>
    public CreatureId? Applier { get; init; }
}

/// <summary>
///     The card raises a creature's maximum HP by <paramref name="Amount"/>, and its HP with it.
/// </summary>
public sealed record CardMaxHp(CardTarget Target, int Amount) : CardStep(Target);

/// <summary>
///     The card does something to a player's orbs, such as channelling one.
/// </summary>
public sealed record CardOrbs(OrbCommand Command) : CardStep(Command.Owner);

/// <summary>
///     Stands for all that the round has changed in HP, block, and powers before the card is played,
///     while its code is read. It never reaches <see cref="CardReader"/>.
/// </summary>
public sealed record EarlierChanges() : CardStep(CardTarget.EveryEnemy);

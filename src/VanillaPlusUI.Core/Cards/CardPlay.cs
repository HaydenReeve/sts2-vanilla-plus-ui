using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Cards;

/// <summary>
///     A card played before the round goes on.
/// </summary>
/// <param name="CardId">
///     The adapter's card identifier, which the display shows as the cause of HP the card takes. See
///     <see cref="HpLoss.Source"/>.
/// </param>
/// <param name="Owner">The player who plays the card.</param>
/// <param name="Steps">
///     What the card does, in order, or <see langword="null"/> when that can't be read for certain.
/// </param>
public sealed record CardPlay(string CardId, CreatureId Owner, IReadOnlyList<CardStep>? Steps)
{
    /// <summary>
    ///     The adapter's own card, which the modifiers of its hits look at.
    /// </summary>
    public object? Card { get; init; }
}

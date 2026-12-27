using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>A card the forecast takes as played.</summary>
/// <param name="Card">
///     The live card, still in its owner's hand.
/// </param>
/// <param name="Play">What it does.</param>
internal sealed record PlayedCard(CardModel Card, CardPlay Play)
{
    /// <summary>
    ///     Each field that the card or what answers it may write to, as unknown, because an answer to one
    ///     of its steps can come before or after that. They are in its <see cref="Trace.Memory"/>.
    /// </summary>
    public Trace InDoubt { get; init; } = Trace.Empty;

    /// <summary>
    ///     Whether the card comes back to its owner's hand, as Particle Wall does.
    /// </summary>
    public bool Returns { get; init; }
}

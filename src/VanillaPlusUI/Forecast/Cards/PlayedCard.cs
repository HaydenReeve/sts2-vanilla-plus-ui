using System.Collections.Generic;
using System.Collections.Immutable;

using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>A card the forecast takes as played.</summary>
/// <param name="Card">
///     The live card, still in its owner's hand.
/// </param>
/// <param name="Play">What it does.</param>
/// <param name="Channelled">
///     The orbs it puts in its owner's empty slots, which never join the live queue.
/// </param>
internal sealed record PlayedCard(CardModel Card, CardPlay Play, IReadOnlyList<OrbModel> Channelled)
{
    /// <summary>
    ///     Each field that the card or what answers it may write to, as unknown, because an answer to one
    ///     of its steps can come before or after that. See <see cref="Trace.Memory"/>.
    /// </summary>
    public ImmutableDictionary<(object Holder, object Name), object?> InDoubt { get; init; } = Trace.Empty.Memory;
}

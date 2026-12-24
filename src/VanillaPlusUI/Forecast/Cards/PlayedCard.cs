using System.Collections.Generic;

using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Cards;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>A card the forecast takes as played.</summary>
/// <param name="Card">
///     The live card, still in its owner's hand.
/// </param>
/// <param name="Play">What it does.</param>
/// <param name="Channelled">
///     The orbs it puts in its owner's empty slots, which never join the live queue.
/// </param>
internal sealed record PlayedCard(CardModel Card, CardPlay Play, IReadOnlyList<OrbModel> Channelled);

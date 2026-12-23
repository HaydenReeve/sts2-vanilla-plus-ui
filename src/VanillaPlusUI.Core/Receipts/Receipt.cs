using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     What happens to one creature over the round, in order, from its HP and block now to the HP of
///     <see cref="CreatureForecast.Likeliest"/>.
/// </summary>
/// <remarks>
///     A round that turns on chance has many receipts. This is one that can happen from start to end,
///     so its lines always add up: the likeliest among those that cost the HP the outcome's
///     <see cref="HpOutcome.HpLosses"/> shows.
/// </remarks>
/// <param name="Creature">The creature.</param>
/// <param name="Hp">Its HP now.</param>
/// <param name="Block">Its block now.</param>
/// <param name="Lines">
///     What happens to it. Changes in block after its death are left out.
/// </param>
/// <param name="Possible">
///     Causes that <paramref name="Lines"/> has nothing from, because they act only when chance goes
///     another way, likeliest first. The same source in another moment counts as another cause. Each is the cause's first line in the likeliest receipt that has
///     it, and its HP and block after belong to that receipt. Its chance is that the cause acts at
///     all.
/// </param>
/// <param name="Chance">
///     The chance that the round goes exactly as <paramref name="Lines"/> says.
/// </param>
/// <param name="Approximate">
///     Whether the forecast dropped unlikely ways the round can go, so every chance here is out of the
///     ones it kept.
/// </param>
public sealed record Receipt
(
    CreatureId Creature,
    int Hp,
    int Block,
    IReadOnlyList<ReceiptLine> Lines,
    IReadOnlyList<ReceiptLine> Possible,
    double Chance,
    bool Approximate
);

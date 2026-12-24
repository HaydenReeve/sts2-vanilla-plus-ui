using System.Collections.Generic;

using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     What happens to one creature over the round, in order, from its HP and block now to the HP of
///     <see cref="CreatureForecast.Likeliest"/>.
/// </summary>
/// <remarks>
///     A round that turns on chance has many receipts. This is one that can happen from start to end,
///     so its lines always add up: the likeliest that costs the HP, brings the block, and deals the
///     damage past the death that the outcome shows. When the forecast dropped every such way, it is the
///     likeliest that ends on the same HP.
/// </remarks>
/// <param name="Hp">The creature's HP now.</param>
/// <param name="Block">Its block now.</param>
/// <param name="Lines">
///     What happens to it. After its death, only the hits it would still have taken are here, so the HP
///     lost and the damage past the death add up to <see cref="HpOutcome.Loss"/>.
/// </param>
/// <param name="Possible">
///     What can happen beyond <paramref name="Lines"/> when chance goes another way, likeliest first,
///     such as a second hit from an orb, or an attack without the Weak it has in a line. Each covers all
///     there is beyond them in the likeliest receipt that has more of the same, and what it costs and
///     leaves belongs to that receipt. Its chance is that there is any more of the same.
/// </param>
/// <param name="Approximate">
///     Whether the forecast dropped unlikely ways the round can go, so every chance here is out of the
///     ones it kept.
/// </param>
public sealed record Receipt
    (int Hp, int Block, IReadOnlyList<ReceiptLine> Lines, IReadOnlyList<ReceiptLine> Possible, bool Approximate);

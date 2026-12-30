using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;

// Only the serializer reads some of these properties.
// ReSharper disable NotAccessedPositionalProperty.Global
// Only the serializer calls some of these getters.
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace VanillaPlusUI.Core.Reports;

/// <summary>
///     One creature of a <see cref="MismatchReport"/>: how it was as the players' turn ended, what the
///     forecast said, and how the round left it.
/// </summary>
/// <param name="Model">
///     The game's identifier of the monster, or of the player's character.
/// </param>
/// <param name="Slot">
///     The number that identifies it in this fight, which the log writes after <c>#</c>.
/// </param>
/// <param name="Side">The side it fights on.</param>
public sealed record ReportedCreature(string Model, int Slot, Side Side)
{
    /// <summary>
    ///     How many of its likeliest outcomes a report lists.
    /// </summary>
    public const int MOST_OUTCOMES = 8;

    /// <summary>
    ///     The slot of the player that owns this summon.
    /// </summary>
    public int? Owner { get; init; }

    /// <summary>
    ///     How it was as the players' turn ended, or <see langword="null"/> when it joined later.
    /// </summary>
    public ReportedState? Before { get; init; }

    /// <summary>
    ///     The identifiers of a player's relics as the turn ended.
    /// </summary>
    public IReadOnlyList<string>? Relics { get; init; }

    /// <summary>
    ///     The identifier of the move that a monster planned.
    /// </summary>
    public string? Move { get; init; }

    /// <summary>The intents of that move.</summary>
    public IReadOnlyList<ReportedIntent>? Planned { get; init; }

    /// <summary>
    ///     The intents that were on the screen, which another mod can change.
    /// </summary>
    public IReadOnlyList<ReportedIntent>? Shown { get; init; }

    /// <summary>
    ///     The likeliest outcomes that the forecast gave it.
    /// </summary>
    public IReadOnlyList<ReportedOutcome>? Forecast { get; init; }

    /// <inheritdoc cref="CreatureForecast.NotPreviewed"/>
    public IReadOnlyList<string>? NotPreviewed { get; init; }

    /// <summary>
    ///     What the forecast said would happen to it at worst, in order.
    /// </summary>
    public IReadOnlyList<ReportedLine>? Receipt { get; init; }

    /// <summary>
    ///     How the round left it. When <see cref="Fits"/> is <see langword="null"/>, the end of the fight
    ///     may have changed it since, or cut the round short.
    /// </summary>
    public required ReportedState After { get; init; }

    /// <summary>
    ///     Whether an outcome of the forecast fits it, or <see langword="null"/> when it wasn't compared.
    /// </summary>
    public bool? Fits { get; init; }

    /// <summary>
    ///     Whether the forecast showed a question mark for it.
    /// </summary>
    internal bool IsMarked => NotPreviewed is
    {
        Count: > 0,
    };

    /// <summary>
    ///     Returns this creature with what <paramref name="forecast"/> says of it.
    /// </summary>
    public ReportedCreature With(ForecastResult forecast)
    {
        CreatureId id = new(Slot);
        return this with
        {
            Forecast
            = ReportedOutcome.All(forecast, id).OrderByDescending(o => o.Chance).Take(MOST_OUTCOMES).ToList(),
            NotPreviewed = OrNothing(forecast.For(id).NotPreviewed),
            Receipt = OrNothing(forecast.Receipts.GetValueOrDefault(id)?.Lines.Select(ReportedLine.Of)),
        };
    }

    /// <summary>
    ///     Returns <paramref name="items"/>, or <see langword="null"/> when there are none, which keeps
    ///     the report short.
    /// </summary>
    public static IReadOnlyList<T>? OrNothing<T>(IEnumerable<T>? items)
    {
        return items?.ToList() is
        {
            Count: > 0,
        } some
            ? some
            : null;
    }
}

/// <summary>How a creature was at one moment.</summary>
public sealed record ReportedState(int Hp, int MaxHp, int Block)
{
    /// <summary>
    ///     The amount of each power, by its identifier. A key with a space is a count that the forecast
    ///     keeps beside the powers.
    /// </summary>
    public IReadOnlyDictionary<string, int>? Powers { get; init; }

    /// <summary>
    ///     The orbs of a player, from the first to be evoked to the last.
    /// </summary>
    public IReadOnlyList<ReportedOrb>? Orbs { get; init; }

    /// <summary>
    ///     Returns <paramref name="state"/> for a report.
    /// </summary>
    public static ReportedState Of(CreatureState state)
    {
        return new ReportedState(state.Hp, state.MaxHp, state.Block)
        {
            Powers = state.Powers.Count > 0 ? state.Powers : null,
            Orbs = ReportedCreature.OrNothing(
                state.Orbs?.Orbs.Select(o => new ReportedOrb(o.Source, o.Passive, o.Evoke))
            ),
        };
    }
}

/// <summary>
///     An orb, with its amounts before modifiers such as Focus.
/// </summary>
public sealed record ReportedOrb(string Model, decimal Passive, decimal Evoke);

/// <summary>
///     An intent, with the damage of each hit when it attacks.
/// </summary>
public sealed record ReportedIntent(string Kind, decimal? Damage = null, int? Hits = null);

/// <summary>
///     The HP and the block that a creature can end on, with the chance of both together.
/// </summary>
public sealed record ReportedOutcome(int Hp, int Block, double Chance)
{
    /// <summary>
    ///     Returns every way that <paramref name="forecast"/> says the round can leave
    ///     <paramref name="creature"/>.
    /// </summary>
    public static IEnumerable<ReportedOutcome> All(ForecastResult forecast, CreatureId creature)
    {
        return forecast
            .Outcomes.GroupBy(b => (b.Ledger[creature].Hp, b.Ledger[creature].Block))
            .Select(g => new ReportedOutcome(g.Key.Hp, g.Key.Block, g.Sum(b => b.Probability)));
    }
}

/// <summary>
///     A <see cref="ReceiptLine"/>, without the fields that the others already imply.
/// </summary>
public sealed record ReportedLine(ReceiptMoment Moment, ReceiptEvent Event, string? Source, int Amount)
{
    /// <summary>
    ///     The <see cref="ReportedCreature.Slot"/> of the creature that dealt the hit.
    /// </summary>
    public int? Dealer { get; init; }

    /// <inheritdoc cref="ReceiptLine.Times"/>
    public int? Times { get; init; }

    /// <inheritdoc cref="ReceiptLine.Modifiers"/>
    public IReadOnlyList<Modifier>? Modifiers { get; init; }

    /// <inheritdoc cref="ReceiptLine.HpModifiers"/>
    public IReadOnlyList<Modifier>? HpModifiers { get; init; }

    /// <inheritdoc cref="ReceiptLine.HpAfter"/>
    public int HpAfter { get; init; }

    /// <inheritdoc cref="ReceiptLine.BlockAfter"/>
    public int BlockAfter { get; init; }

    /// <summary>
    ///     The chance that it happens, or <see langword="null"/> when it is certain.
    /// </summary>
    public double? Chance { get; init; }

    /// <summary>
    ///     Returns <paramref name="line"/> for a report.
    /// </summary>
    public static ReportedLine Of(ReceiptLine line)
    {
        return new ReportedLine(line.Moment, line.Event, line.Source, line.Amount)
        {
            Dealer = line.Dealer?.Value,
            Times = line.Times > 1 ? line.Times : null,
            Modifiers = ReportedCreature.OrNothing(line.Modifiers),
            HpModifiers = ReportedCreature.OrNothing(line.HpModifiers),
            HpAfter = line.HpAfter,
            BlockAfter = line.BlockAfter,
            Chance = line.Certain ? null : line.Chance,
        };
    }
}

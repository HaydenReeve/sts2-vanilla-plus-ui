using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

using VanillaPlusUI.Core.Odds;

// Only the serializer reads some of these properties.
// ReSharper disable NotAccessedPositionalProperty.Global
// Only the serializer calls some of these getters.
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace VanillaPlusUI.Core.Reports;

/// <summary>
///     How a round differed from its forecast.
/// </summary>
public enum MismatchVerdict
{
    /// <summary>
    ///     No outcome of the forecast fits every creature's HP and block.
    /// </summary>
    Mismatch,

    /// <summary>
    ///     The fight ended, and an outcome of the forecast fits every creature's HP but not its block.
    /// </summary>
    BlockMismatch,
}

/// <summary>
///     A round that the forecast got wrong, with the details needed to find out why. It names things
///     by their identifiers in the game and in mod manifests, and has no field for a player's name,
///     account, or files.
/// </summary>
public sealed record MismatchReport
{
    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    ///     The version of this format. It goes up when a field changes its meaning or goes away.
    /// </summary>
    public int SchemaVersion => 1;

    /// <summary>The version of this mod.</summary>
    public string? ModVersion { get; init; }

    /// <summary>The version of the game.</summary>
    public string? GameVersion { get; init; }

    /// <summary>How the round differed.</summary>
    public required MismatchVerdict Verdict { get; init; }

    /// <inheritdoc cref="ForecastResult.Truncated"/>
    public bool Truncated { get; init; }

    /// <summary>Whether the round ended the fight.</summary>
    public bool FightEnded { get; init; }

    /// <summary>The number of the round.</summary>
    public required int Round { get; init; }

    /// <summary>How many players are in the fight.</summary>
    public required int PlayerCount { get; init; }

    /// <summary>
    ///     Whether the players are on more than one machine.
    /// </summary>
    public bool IsMultiplayer { get; init; }

    /// <summary>
    ///     The game's identifier of the encounter.
    /// </summary>
    public string? EncounterId { get; init; }

    /// <summary>
    ///     Whether the forecast was wrong with no question mark to warn of it. Every creature that doesn't
    ///     fit needs its own mark. When each fits alone and only the combination is wrong, a mark on one
    ///     of them is enough.
    /// </summary>
    public bool HasUnmarkedMismatch
    {
        get
        {
            List<ReportedCreature> compared = Creatures.Where(c => c.Fits is not null).ToList();
            List<ReportedCreature> wrong = compared.Where(c => c.Fits == false).ToList();
            return wrong.Count > 0 ? wrong.Exists(c => !c.IsMarked) : !compared.Exists(c => c.IsMarked);
        }
    }

    /// <summary>The loaded mods that change gameplay.</summary>
    public IReadOnlyList<ReportedMod> GameplayMods { get; init; } = [];

    /// <summary>
    ///     Every creature of the round, in combat order, then those that joined.
    /// </summary>
    public required IReadOnlyList<ReportedCreature> Creatures { get; init; }

    /// <summary>
    ///     What the game recorded after the players' turn ended, in order.
    /// </summary>
    public IReadOnlyList<ReportedEvent> History { get; init; } = [];

    /// <summary>
    ///     Returns the report as one line of JSON.
    /// </summary>
    public string ToJson()
    {
        return JsonSerializer.Serialize(this, json);
    }
}

/// <summary>A mod that changes gameplay.</summary>
/// <param name="Id">The identifier in its manifest.</param>
/// <param name="Version">The version in its manifest.</param>
public sealed record ReportedMod(string Id, string? Version);

/// <summary>
///     Something that the game noted during the round.
/// </summary>
/// <param name="Kind">
///     What happened, such as <c>DamageReceived</c>.
/// </param>
/// <param name="Slot">
///     The <see cref="ReportedCreature.Slot"/> of the creature that it happened to, or that did it.
/// </param>
public sealed record ReportedEvent(string Kind, int? Slot)
{
    /// <summary>
    ///     The <see cref="ReportedCreature.Slot"/> of the creature that caused it.
    /// </summary>
    public int? By { get; init; }

    /// <summary>
    ///     The identifier of the card, power, or move behind it.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>
    ///     The HP lost, the block or summon's HP gained, or the change to the power.
    /// </summary>
    public decimal? Amount { get; init; }

    /// <summary>The damage that block stopped.</summary>
    public int? Blocked { get; init; }
}

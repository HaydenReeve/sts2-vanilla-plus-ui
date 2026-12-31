using System.Collections.Generic;
using System.Linq;

// Only the serializer calls some of these getters.
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace VanillaPlusUI.Core.Reports;

/// <summary>
///     How the forecasts of one fight did. A round is wrong, right but marked with a <c>?</c>, or
///     right.
/// </summary>
public sealed record FightCount
{
    /// <summary>
    ///     The version of this format. It goes up when a field changes its meaning or goes away.
    /// </summary>
    public int SchemaVersion => 1;

    /// <summary>The version of this mod.</summary>
    public string? ModVersion { get; init; }

    /// <summary>The version of the game.</summary>
    public string? GameVersion { get; init; }

    /// <summary>
    ///     The rounds that were compared with their forecast.
    /// </summary>
    public int Rounds { get; init; }

    /// <summary>The rounds that ended wrong.</summary>
    public int WrongRounds { get; init; }

    /// <summary>
    ///     The rounds that ended right, but showed a <c>?</c> for something that the forecast can't work
    ///     out. Chance alone doesn't count.
    /// </summary>
    public int MarkedRounds { get; init; }

    /// <summary>
    ///     The rounds that had no forecast. The other numbers here leave them out.
    /// </summary>
    public int MissingRounds { get; init; }

    /// <summary>
    ///     The number of rounds, right or wrong, in which each thing caused a <c>?</c>. The keys are the
    ///     identifiers of the things.
    /// </summary>
    public IReadOnlyDictionary<string, int> Causes { get; init; } = new Dictionary<string, int>();

    /// <summary>
    ///     Returns this count with one more round, in which each of <paramref name="causes"/> caused a
    ///     <c>?</c>.
    /// </summary>
    public FightCount With(bool isRight, IEnumerable<string> causes)
    {
        List<string> named = causes.Distinct().ToList();
        Dictionary<string, int> counts = new(Causes);
        foreach (string cause in named)
            counts[cause] = counts.GetValueOrDefault(cause) + 1;

        return this with
        {
            Rounds = Rounds + 1,
            WrongRounds = WrongRounds + (isRight ? 0 : 1),
            MarkedRounds = MarkedRounds + (isRight && named.Count > 0 ? 1 : 0),
            Causes = counts,
        };
    }

    /// <summary>Returns the count as one line of JSON.</summary>
    public string ToJson()
    {
        return ReportJson.Write(this);
    }
}

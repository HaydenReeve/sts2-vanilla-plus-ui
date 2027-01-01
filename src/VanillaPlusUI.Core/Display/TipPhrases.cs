using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace VanillaPlusUI.Core.Display;

/// <summary>
///     The words of the mod in one language. Each language is a JSON file in the <c>Localization</c>
///     folder, named after the game's code for it. The names of cards, powers, and relics come from
///     the game itself.
/// </summary>
public sealed record TipPhrases
{
    private const string FALLBACK = "eng";

    private static readonly ConcurrentDictionary<string, TipPhrases> read = new();

    /// <summary>The players' turn-end effects.</summary>
    public required string YourTurnEnds { get; init; }

    /// <summary>The enemies' turn-start effects.</summary>
    public required string EnemyTurnStarts { get; init; }

    /// <summary>The enemies' moves.</summary>
    public required string EnemiesAct { get; init; }

    /// <summary>The enemies' turn-end effects.</summary>
    public required string EnemyTurnEnds { get; init; }

    /// <summary>
    ///     The effects at the start of the players' next turn.
    /// </summary>
    public required string YourTurnStarts { get; init; }

    /// <summary>
    ///     The chance that something happens, with a place for the odds, such as 64%.
    /// </summary>
    public required string Chance { get; init; }

    /// <summary>
    ///     What follows the name of Doom when it will kill in the round after this one.
    /// </summary>
    public required string DueNextRound { get; init; }

    /// <summary>
    ///     What follows the name of Doom when it spares the creature, with a place for how much more
    ///     damage would have let it kill.
    /// </summary>
    public required string AfterDamage { get; init; }

    /// <summary>
    ///     What stands between the worst HP and the others that the creature can end on.
    /// </summary>
    public required string Or { get; init; }

    /// <summary>
    ///     The heading over what the forecast leaves out.
    /// </summary>
    public required string NotCounted { get; init; }

    /// <summary>
    ///     What stands for all that has no name a player would know, which is code of another mod's.
    /// </summary>
    public required string AnotherMod { get; init; }

    /// <summary>
    ///     The name of the tickbox that lets the mod report what goes wrong in it.
    /// </summary>
    public required string SendReports { get; init; }

    /// <summary>
    ///     What that tickbox sends, for its tooltip.
    /// </summary>
    public required string SendReportsDetails { get; init; }

    /// <summary>
    ///     The title of the question that asks once whether to send reports.
    /// </summary>
    public required string AskForReports { get; init; }

    /// <summary>
    ///     The text of that question, with a place for the name of the tickbox.
    /// </summary>
    public required string AskForReportsDetails { get; init; }

    /// <summary>
    ///     Returns the words in <paramref name="language"/>, which is the game's code for it, such as
    ///     <c>zhs</c>. They are in English when the mod has no file for the language.
    /// </summary>
    public static TipPhrases In(string language)
    {
        return read.GetOrAdd(
            language,
            static code =>
            {
                using Stream file = Open(code) ?? Open(FALLBACK)!;
                return JsonSerializer.Deserialize<TipPhrases>(file)!;
            }
        );
    }

    private static Stream? Open(string language)
    {
        return typeof(TipPhrases).Assembly.GetManifestResourceStream($"Localization.{language}.json");
    }
}

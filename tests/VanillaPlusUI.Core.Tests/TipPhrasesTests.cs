using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Shouldly;

using VanillaPlusUI.Core.Display;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class TipPhrasesTests
{
    private static readonly string[] withPlace =
    [
        nameof(TipPhrases.Chance), nameof(TipPhrases.AfterDamage), nameof(TipPhrases.AskForReportsDetails),
    ];

    /// <summary>
    ///     The languages a player can choose in the game, as of v0.115.0. The game also has Arabic, and
    ///     hides it.
    /// </summary>
    public static TheoryData<string> Languages { get; } =
    [
        "deu", "eng", "esp", "fra", "ind", "ita", "jpn", "kor", "pol", "ptb", "rus", "spa", "tha", "tur", "zhs",
        "zht",
    ];

    /// <summary>
    ///     A figure or a name takes the place of <c>{0}</c>, and no other phrase has room for one.
    /// </summary>
    [Theory]
    [MemberData(nameof(Languages))]
    public void EveryLanguageHasEveryPhrase(string language)
    {
        foreach ((string name, string phrase) in PhrasesIn(language))
        {
            phrase.ShouldNotBeNullOrWhiteSpace(name);
            phrase.Trim().ShouldBe(phrase, name);
            phrase.Count(c => c is '{' or '}').ShouldBe(withPlace.Contains(name) ? 2 : 0, name);
            string.Format(phrase, "64%").Contains("64%").ShouldBe(withPlace.Contains(name), name);
        }
    }

    /// <summary>
    ///     The tickbox for reports is in English everywhere until its words are translated, because it
    ///     says what the player agrees to.
    /// </summary>
    [Theory]
    [MemberData(nameof(Languages))]
    public void OnlyEnglishAndTheTickboxForReportsAreInEnglish(string language)
    {
        IReadOnlyDictionary<string, string> english = PhrasesIn("eng");

        PhrasesIn(language)
            .Where(p => english[p.Key] == p.Value)
            .Select(p => p.Key)
            .ShouldBe(
                language == "eng"
                    ? english.Keys
                    : [nameof(TipPhrases.SendReports), nameof(TipPhrases.SendReportsDetails)]
            );
    }

    /// <summary>
    ///     Such as Arabic, or one that the game adds later.
    /// </summary>
    [Fact]
    public void ALanguageWithoutAFileIsInEnglish()
    {
        TipPhrases.In("ara").ShouldBe(TipPhrases.In("eng"));
    }

    private static IReadOnlyDictionary<string, string> PhrasesIn(string language)
    {
        TipPhrases phrases = TipPhrases.In(language);
        return typeof(TipPhrases)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .ToDictionary(p => p.Name, p => (string)p.GetValue(phrases)!);
    }
}

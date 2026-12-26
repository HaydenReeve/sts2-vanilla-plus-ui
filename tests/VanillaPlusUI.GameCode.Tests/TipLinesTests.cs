using System;
using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Display;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     How an effect that is wider than the tooltip goes into rows. Every letter here is 10 wide, and
///     a row has room for 30 of them.
/// </summary>
public class TipLinesTests
{
    private const float LETTER = 10f;
    private const float ROOM = 30f * LETTER;
    private const string SWORD = "[sword]";

    /// <summary>
    ///     The row that ran past the edge: a sword, and a modifier with no picture and a long name.
    /// </summary>
    [GameFact]
    public void ALongModifierGoesOnInTheNextRow()
    {
        TipLines lines = Of(Icon(), Figure("5"), Name("Frosted Harbor Covenant", 6f), Figure("+1", 9f));

        Told(lines).ShouldBe([$"{SWORD} 5 Frosted Harbor", "Covenant +1"]);
        // The skull has room beside the second row, so it takes none of its own.
        ForecastTip.RowsOf(lines.Widths, 50f).ShouldBe([0, 1]);
    }

    /// <summary>
    ///     A row breaks between the parts of an effect too, and the shield stays with its number.
    /// </summary>
    [GameFact]
    public void AThirdPartGoesOnAfterTheSecond()
    {
        TipLines lines = Of(
            Icon(),
            Figure("19"),
            Name("Frosted Harbor Covenant", 6f),
            Figure("+5", 9f),
            Icon() with { Before = 6f },
            Figure("\u22122")
        );

        Told(lines).ShouldBe([$"{SWORD} 19 Frosted Harbor", $"Covenant +5 {SWORD} \u22122"]);
    }

    /// <summary>
    ///     A name can take as many rows as it needs, and its icon stays with the first word.
    /// </summary>
    [GameFact]
    public void ANameWiderThanTwoRowsTakesThree()
    {
        TipLines lines = Of(
            Icon(),
            Name("The Extraordinarily Long Name Of A Relic That Another Mod Has Added"),
            Figure("x2", 5f),
            Figure("\u221212", 9f)
        );

        Told(lines)
            .ShouldBe(
                [$"{SWORD} The Extraordinarily Long", "Name Of A Relic That Another", "Mod Has Added x2 \u221212"]
            );
    }

    /// <summary>
    ///     The last word goes down with its figure, though the word alone would fit.
    /// </summary>
    [GameFact]
    public void AFigureStaysWithTheLastWord()
    {
        Told(Of(Name("Abcdefghij Abcdefghij Abcdef"), Figure("x2", 5f), Figure("+1", 9f)))
            .ShouldBe(["Abcdefghij Abcdefghij", "Abcdef x2 +1"]);
    }

    /// <summary>
    ///     Only a word that is wider than a row is cut short, by as much as it must be. Its icon and its
    ///     figure stay beside it.
    /// </summary>
    [GameFact]
    public void AWordWiderThanARowIsCutShort()
    {
        string word = new('w', 40);

        Told(Of(Name($"A {word} B"))).ShouldBe(["A", $"{new string('w', 29)}\u2026", "B"]);
        // The icon takes 30, the gap 9, and the figure 20.
        Told(Of(Icon(), Name(word), Figure("+1", 9f))).ShouldBe([$"{SWORD} {new string('w', 23)}\u2026 +1"]);
    }

    /// <summary>
    ///     A text without spaces breaks wherever the engine says that it can.
    /// </summary>
    [GameFact]
    public void ATextWithoutSpacesBreaksBetweenItsCharacters()
    {
        string name = string.Concat(Enumerable.Repeat("海克斯科技大乱斗", 5));
        TipLines lines = new(ROOM, WidthOf, text => Enumerable.Range(1, text.Length - 1).ToList());
        lines.Add(Icon());
        lines.Add(Name(name));
        lines.Add(Figure("+1", 9f));
        lines.EndEffect();

        Told(lines).ShouldBe([$"{SWORD} {name[..27]}", $"{name[27..]} +1"]);
    }

    /// <summary>
    ///     An effect that fits is one line with the pieces that it was given, and nothing asks where its
    ///     words end.
    /// </summary>
    [GameFact]
    public void AnEffectThatFitsStaysAsItIs()
    {
        TipPiece[] first = [Icon(), Name("Orichalcum"), Figure("+6", 9f)];
        TipPiece[] second = [Icon(), Name("Burn"), Figure("x2", 5f), Figure("\u22124", 9f)];
        TipLines lines = new(ROOM, WidthOf, _ => throw new InvalidOperationException());

        foreach (TipPiece[] effect in new[] { first, second })
        {
            foreach (TipPiece piece in effect)
                lines.Add(piece);

            lines.EndEffect();
        }

        lines[0].ToArray().ShouldBe(first);
        lines[1].ToArray().ShouldBe(second);
        lines.Widths.ShouldBe([159f, 124f]);
    }

    /// <summary>
    ///     A tooltip that is written again leaves nothing for a garbage collection.
    /// </summary>
    [GameFact]
    public void AnEffectThatFitsAllocatesNothing()
    {
        const int TIMES = 100;
        const long SMALLEST_OBJECT = 24L;
        TipPiece[] effect = [Icon(), Name("Orichalcum"), Figure("+6", 9f)];
        TipLines lines = Of(effect);
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < TIMES; i++)
        {
            lines.Clear();
            foreach (TipPiece piece in effect)
                lines.Add(piece);

            lines.EndEffect();
        }

        // The runtime can allocate a little by itself, once, as it compiles the loop.
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBeLessThan(TIMES * SMALLEST_OBJECT);
    }

    /// <summary>
    ///     Words after a name wrap too, and the first of them stays with the name.
    /// </summary>
    [GameFact]
    public void WordsAfterANameWrap()
    {
        Told(Of(Icon(), Name("Abcdefghij Abcdef"), Name("due next round?", 9f) with { CanStart = false }))
            .ShouldBe([$"{SWORD} Abcdefghij Abcdef due next", "round?"]);
    }

    private static TipLines Of(params TipPiece[] effect)
    {
        TipLines lines = new(
            ROOM,
            WidthOf,
            text => Enumerable.Range(1, text.Length - 1).Where(i => text[i - 1] == ' ').ToList()
        );
        foreach (TipPiece piece in effect)
            lines.Add(piece);

        lines.EndEffect();
        return lines;
    }

    /// <summary>
    ///     Returns what each line says, after a check that none is wider than a row.
    /// </summary>
    private static List<string> Told(TipLines lines)
    {
        lines.Widths.ShouldAllBe(w => w <= ROOM);
        return lines
            .Widths.Select((_, i) => string.Join(
                    " ",
                    lines[i].ToArray().Select(p => p.Text.Length > 0 ? p.Text : SWORD)
                )
            )
            .ToList();
    }

    private static TipPiece Icon()
    {
        return new TipPiece(30f) { CanStart = true };
    }

    /// <summary>
    ///     A name with a gap before it starts a part of its own. Without one it follows its icon.
    /// </summary>
    private static TipPiece Name(string text, float before = 0f)
    {
        return new TipPiece(WidthOf(text)) { Text = text, Before = before, CanStart = before > 0f, IsWords = true };
    }

    private static TipPiece Figure(string text, float before = 0f)
    {
        return new TipPiece(WidthOf(text)) { Text = text, Before = before };
    }

    private static float WidthOf(string text)
    {
        return text.Length * LETTER;
    }
}

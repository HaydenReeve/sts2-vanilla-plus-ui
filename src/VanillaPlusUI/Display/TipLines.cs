using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     One picture or one text in a row of the tooltip.
/// </summary>
/// <param name="Width">
///     How far it reaches, with the space that a picture keeps after it.
/// </param>
internal readonly record struct TipPiece(float Width)
{
    /// <summary>
    ///     What it draws, or <see langword="null"/> when it is a text.
    /// </summary>
    public Icon? Picture { get; init; }

    /// <summary>How tall the picture is.</summary>
    public float Height { get; init; }

    /// <summary>
    ///     What it says, or an empty text when it is a picture.
    /// </summary>
    public string Text { get; init; } = "";

    /// <summary>The colour of the text.</summary>
    public Color Color { get; init; }

    /// <summary>Whether the text is bold.</summary>
    public bool IsBold { get; init; }

    /// <summary>
    ///     The gap between it and the piece before it on the same row.
    /// </summary>
    public float Before { get; init; }

    /// <summary>
    ///     Whether a row can start with it. Otherwise it stays beside the piece before it.
    /// </summary>
    public bool CanStart { get; init; }

    /// <summary>
    ///     Whether it is words, which can go on in the next row. A number is always whole.
    /// </summary>
    public bool IsWords { get; init; }
}

/// <summary>
///     The lines that the effects of a tooltip take. An effect is one line, unless it is wider than a
///     row. Then it breaks between its parts and between the words in them.
/// </summary>
/// <param name="room">How wide a row is.</param>
/// <param name="widthOf">Returns how wide a text is.</param>
/// <param name="breaksOf">
///     Returns where in a text each word after the first one starts.
/// </param>
internal sealed class TipLines(float room, Func<string, float> widthOf, Func<string, IReadOnlyList<int>> breaksOf)
{
    private readonly List<TipPiece> effect = [];
    private readonly List<int> ends = [];
    private readonly List<TipPiece> pieces = [];
    private readonly List<float> widths = [];
    private readonly List<Word> words = [];

    /// <summary>How wide each line is.</summary>
    public IReadOnlyList<float> Widths => widths;

    /// <summary>
    ///     The pieces of a line, from left to right.
    /// </summary>
    public ReadOnlySpan<TipPiece> this[int line] =>
        CollectionsMarshal.AsSpan(pieces)[(line == 0 ? 0 : ends[line - 1])..ends[line]];

    /// <summary>Takes every line away.</summary>
    public void Clear()
    {
        pieces.Clear();
        ends.Clear();
        widths.Clear();
    }

    /// <summary>Adds the next piece of an effect.</summary>
    public void Add(TipPiece piece)
    {
        effect.Add(piece);
    }

    /// <summary>
    ///     Ends the effect, and sets it out in as many lines as it needs.
    /// </summary>
    public void EndEffect()
    {
        float width = -effect[0].Before;
        foreach (TipPiece piece in effect)
            width += piece.Before + piece.Width;

        if (width > room)
            Wrap();
        else
        {
            pieces.AddRange(effect);
            EndLine(width);
        }

        effect.Clear();
    }

    /// <summary>
    ///     Fills one line after another. What has to stay together goes down to the next line together,
    ///     and only a word that is too wide for a whole line is cut short.
    /// </summary>
    private void Wrap()
    {
        words.Clear();
        foreach (TipPiece piece in effect)
            AddWords(piece);

        float x = 0f;
        int end;

        for (int start = 0; start < words.Count; start = end)
        {
            float width = words[start].Piece.Width;
            for (end = start + 1; end < words.Count && !words[end].Piece.CanStart; end++)
                width += words[end].Piece.Before + words[end].Piece.Width;

            float before = words[start].Piece.Before;
            bool startsLine = start == 0 || x + before + width > room;
            if (startsLine && start > 0)
                EndLine(x);

            if (width > room)
            {
                Cut(start, end, width - room);
                width = room;
            }

            x = startsLine ? width : x + before + width;
            for (int i = start; i < end; i++)
                Place(words[i], startsLine && i == start);
        }

        EndLine(x);
    }

    /// <summary>
    ///     Adds <paramref name="piece"/> to <see cref="words"/>, word by word.
    /// </summary>
    private void AddWords(TipPiece piece)
    {
        if (!piece.IsWords)
        {
            words.Add(new Word(piece, null));
            return;
        }

        string text = piece.Text;
        IReadOnlyList<int> breaks = breaksOf(text);
        int from = 0;
        int last = 0;

        for (int i = 0; i <= breaks.Count; i++)
        {
            int next = i < breaks.Count ? breaks[i] : text.Length;
            int to = from + text.AsSpan(from, next - from).TrimEnd().Length;
            string word = text[from..to];
            string? gap = from > 0 ? text[last..from] : null;
            TipPiece part = piece with { Text = word, Width = widthOf(word) };
            if (gap is not null)
                part = part with { Before = gap.Length > 0 ? widthOf(gap) : 0f, CanStart = true };

            words.Add(new Word(part, gap));
            last = to;
            from = next;
        }
    }

    /// <summary>
    ///     Cuts the name among the words from <paramref name="start"/> to <paramref name="end"/>, so that
    ///     they are <paramref name="excess"/> less wide. A number is never cut.
    /// </summary>
    private void Cut(int start, int end, float excess)
    {
        int at = words.FindIndex(start, end - start, w => w.Piece.IsWords);
        if (at < 0)
            return;

        TipPiece piece = words[at].Piece;
        string cut = Fit(piece.Text, piece.Width - excess);
        words[at] = words[at] with { Piece = piece with { Text = cut, Width = widthOf(cut) } };
    }

    /// <summary>
    ///     Returns as much of the start of <paramref name="word"/> as is <paramref name="most"/> wide with
    ///     the dots after it.
    /// </summary>
    private string Fit(string word, float most)
    {
        int kept = 0;
        int over = word.Length;

        while (over - kept > 1)
        {
            int middle = (kept + over) / 2;
            if (widthOf($"{word[..middle]}\u2026") <= most)
                kept = middle;
            else
                over = middle;
        }

        return $"{word[..kept]}\u2026";
    }

    /// <summary>
    ///     Puts a word on the line. It is one text with the word before it when both come from the same
    ///     one. That way, a line takes few labels.
    /// </summary>
    private void Place(Word word, bool startsLine)
    {
        (TipPiece piece, string? gap) = word;

        if (startsLine || gap is null)
        {
            pieces.Add(piece);
            return;
        }

        TipPiece line = pieces[^1];
        pieces[^1] = line with
        {
            Text = $"{line.Text}{gap}{piece.Text}", Width = line.Width + piece.Before + piece.Width,
        };
    }

    private void EndLine(float width)
    {
        ends.Add(pieces.Count);
        widths.Add(width);
    }

    /// <summary>A piece, or one word of it.</summary>
    /// <param name="Gap">
    ///     What is between it and the word before it in the same text, or <see langword="null"/> when no
    ///     word is.
    /// </param>
    private readonly record struct Word(TipPiece Piece, string? Gap);
}

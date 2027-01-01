using Godot;

using MegaCrit.Sts2.addons.mega_text;

using VanillaPlusUI.Core.Display;

namespace VanillaPlusUI.Display;

/// <summary>
///     Writes a <see cref="Sum"/> in a row. It makes its labels when a round first needs them, because
///     most creatures never do.
/// </summary>
internal sealed class SumRow
{
    private readonly Reused<TextureRect> cards;
    private readonly Reused<MegaLabel> numbers;
    private readonly Control root = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly LineSize size;

    /// <summary>
    ///     Adds an empty row to <paramref name="parent"/>, in the font of <paramref name="like"/>.
    /// </summary>
    public SumRow(Control parent, MegaLabel like, LineSize size)
    {
        this.size = size;
        parent.AddChild(root);
        numbers = new Reused<MegaLabel>(() => Digits.Add(root, like, size.Font), 0);
        cards = new Reused<TextureRect>(MakeCard, 0);
    }

    /// <summary>
    ///     Writes <paramref name="sum"/>, with a colour on each number that differs from
    ///     <paramref name="before"/>. Returns how far it reaches, with the gap after it.
    /// </summary>
    public float Write(Sum sum, Sum before)
    {
        numbers.Restart();
        cards.Restart();
        float x = 0f;
        x = Write(sum.FromHand, before.FromHand, x);
        x = Write(sum.ToHand, before.ToHand, x);
        x = Write(sum.Gain, before.Gain, x);
        x = Write(sum.Damage, before.Damage, x);

        foreach (MegaLabel left in numbers.Spare)
            left.Visible = false;
        foreach (TextureRect left in cards.Spare)
            left.Visible = false;

        return x;
    }

    /// <summary>
    ///     Starts the row at <paramref name="left"/>, with its middle at <paramref name="middle"/>.
    /// </summary>
    public void Place(float left, float middle)
    {
        root.Position = new Vector2(left, middle);
    }

    private float Write(SumTerm term, SumTerm before, float x)
    {
        const float GAP = 8f;
        const float CARD = 23f;
        const float BEFORE_CARD = 4f;
        const float PAST_CARD = 2f;

        if (term.Amount == 0)
            return x;

        Color color = Line.ColorOf(
            (term.Amount - before.Amount) switch
            {
                > 0 => Change.Better,
                < 0 => Change.Worse,
                _ => Change.None,
            }
        );
        float gap = GAP * size.Scale;
        if (term.Cards == 0)
            return Write(TipText.Signed(term.Amount), color, x) + gap;

        x = Write(TipText.Signed(term.Amount / term.Cards), Line.ColorOf(Change.None), x);
        x += BEFORE_CARD * size.Scale;
        TextureRect card = cards.Take();
        card.Visible = true;
        Rect2 ink = Art.CardIcon.DrawOn(card, CARD * size.Scale);
        card.Position = Icon.PlaceOf(ink, x, 0f);
        return Write($"x{term.Cards}", color, x + ink.Size.X + (PAST_CARD * size.Scale)) + gap;
    }

    private float Write(string text, Color color, float x)
    {
        MegaLabel number = numbers.Take();
        number.Visible = true;
        number.Text = text;
        Digits.SetColor(number, color);
        Digits.Place(number, x, 0f, size.Font);
        return x + Digits.WidthOf(number, text, size.Font);
    }

    private TextureRect MakeCard()
    {
        TextureRect card = new()
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        root.AddChild(card);
        return card;
    }
}

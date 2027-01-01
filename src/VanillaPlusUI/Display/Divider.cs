using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     Separates a line under a health bar from the power icons below it. It is the gold line of the
///     game's timeline, with a shadow. It fades out at its right end alone, because a faded left end
///     would be gone above the first icon. Everything about its look is here.
/// </summary>
internal sealed class Divider
{
    /// <summary>
    ///     How much further down the power icons are for it. Both sides of it have 3 more than its own
    ///     height needs, so that the rows don't crowd it.
    /// </summary>
    public const float SPACE = 13f;

    /// <summary>
    ///     How far below the bar's middle line it starts, without the distance that the line pushes the
    ///     power icons down.
    /// </summary>
    private const float DOWN = 4.5f;

    private const float HEIGHT = 3f;

    /// <summary>
    ///     How far inside the bar its left end is.
    /// </summary>
    private const float INSIDE = 3f;

    /// <summary>
    ///     How much of its right end fades out, however wide the bar is.
    /// </summary>
    private const int FADE = 64;

    private static readonly GradientTexture2D fading = new()
    {
        Gradient = new Gradient
        {
            Colors = [Colors.White, new Color(1f, 1f, 1f, 0f)], Offsets = [1f / (FADE + 1), 1f],
        },
        Width = FADE + 1,
        Height = 1,
    };

    private readonly NinePatchRect line = Strip(new Color(0.902f, 0.788f, 0.478f));
    private readonly NinePatchRect shadow = Strip(new Color(0f, 0f, 0f, 0.85f));
    private (Vector2 Icons, float Width)? shown;

    /// <summary>
    ///     Adds a hidden divider to <paramref name="parent"/>.
    /// </summary>
    public Divider(Node parent)
    {
        parent.AddChild(shadow);
        parent.AddChild(line);
    }

    /// <summary>
    ///     Shows it above the power icons of a bar that is <paramref name="width"/> wide.
    ///     <paramref name="icons"/> is the bar's left end, and how far down the line pushes them.
    /// </summary>
    public void Show(Vector2 icons, float width)
    {
        if (shown == (icons, width))
            return;

        shown = (icons, width);
        line.Position = icons + new Vector2(INSIDE, DOWN);
        shadow.Position = line.Position + new Vector2(0f, 1.5f);
        line.Size = shadow.Size = new Vector2(width - INSIDE, HEIGHT);
        line.Visible = shadow.Visible = true;
    }

    /// <summary>Hides it until the next time.</summary>
    public void Hide()
    {
        shown = null;
        line.Visible = shadow.Visible = false;
    }

    private static NinePatchRect Strip(Color tint)
    {
        return new NinePatchRect
        {
            Texture = fading,
            PatchMarginRight = FADE,
            Modulate = tint,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
    }
}

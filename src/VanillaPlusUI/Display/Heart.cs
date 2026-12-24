using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     What the heart shows of a creature. Every number is a share of its maximum HP.
/// </summary>
/// <param name="Had">The HP it has now.</param>
/// <param name="Worst">The HP left in the worst case.</param>
/// <param name="Best">The HP left in the best case.</param>
/// <param name="Poison">The HP that Poison takes.</param>
/// <param name="Dead">
///     1 when it dies, <see cref="MAY_DIE"/> when it may, and 0 when it lives.
/// </param>
internal readonly record struct HeartState(float Had, float Worst, float Best, float Poison, float Dead)
{
    public const float MAY_DIE = 0.6f;
}

/// <summary>
///     The heart at the end of a line, and the skull in its place. Each change plays once.
/// </summary>
internal sealed class Heart
{
    /// <summary>
    ///     How long the longest change takes, after which nothing in the picture moves.
    /// </summary>
    private const float SETTLED = 1.05f;

    /// <summary>
    ///     How much larger the node is than the slot on each side, for the halves of the heart as they
    ///     fall.
    /// </summary>
    private const float MARGIN = 20f;

    private const float ABOVE = 32f;
    private const float BELOW = 42f;

    private readonly ShaderMaterial material = HeartShader.NewMaterial();

    private readonly ColorRect node = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

    private HeartState? shown;
    private Tween? tween;

    public Heart(Node parent)
    {
        node.Material = material;
        parent.AddChild(node);
    }

    /// <summary>
    ///     Puts the heart, or the skull, where <paramref name="layout"/> has it.
    /// </summary>
    public void Place(LineLayout layout)
    {
        float scale = layout.SlotScale;
        node.Position = new Vector2(layout.Slot - (MARGIN * scale), -ABOVE * scale);
        node.Size = new Vector2(layout.SlotWidth + (2f * MARGIN * scale), (ABOVE + BELOW) * scale);
        // The middle of the heart is a little below the middle of its number.
        material.SetShaderParameter(
            "heart",
            HeartShader.BoxOf(MARGIN * scale, (ABOVE + 1.5f) * scale, layout.SlotHeight)
        );
        material.SetShaderParameter("face", new Vector2((MARGIN * scale) + (layout.SlotWidth / 2f), ABOVE * scale));
        if (layout.Skull is
            { } skull)
            material.SetShaderParameter("stands", new Vector2(skull.Height, skull.Down));
    }

    /// <summary>
    ///     Changes to <paramref name="next"/>, and returns whether that is a change. The first state after
    ///     <see cref="Clear"/> changes from the HP the creature has.
    /// </summary>
    public bool Show(HeartState next)
    {
        if (next == shown)
            return false;

        HeartState last = shown ?? new HeartState(next.Had, next.Had, next.Had, 0f, 0f);
        shown = next;
        node.Visible = true;
        material.SetShaderParameter("share", new Vector2(last.Worst, next.Worst));
        material.SetShaderParameter("dead", new Vector2(last.Dead, next.Dead));
        material.SetShaderParameter("had", next.Had);
        material.SetShaderParameter("poison", next.Poison);
        material.SetShaderParameter("best", next.Best);
        tween?.Kill();

        if (!Motion.Plays || !node.IsVisibleInTree())
        {
            material.SetShaderParameter("since", SETTLED);
            return true;
        }

        material.SetShaderParameter("since", 0f);
        tween = node.CreateTween();
        tween.TweenProperty(material, "shader_parameter/since", SETTLED, SETTLED);
        return true;
    }

    /// <summary>
    ///     Hides the heart and forgets what it showed, because nothing is lost.
    /// </summary>
    public void Clear()
    {
        tween?.Kill();
        shown = null;
        node.Visible = false;
    }
}

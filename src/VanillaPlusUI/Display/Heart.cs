using System;

using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     What the heart shows of a creature. Every number is a share of its maximum HP.
/// </summary>
/// <param name="Had">The HP it has now.</param>
/// <param name="Worst">The HP left in the worst case.</param>
/// <param name="Best">The HP left in the best case.</param>
/// <param name="Poison">The HP that Poison takes.</param>
internal readonly record struct HeartState(float Had, float Worst, float Best, float Poison)
{
    /// <summary>
    ///     Whether it dies, or may die, so that the skull is in the heart's place.
    /// </summary>
    public bool Dies => Worst <= 0f;

    /// <summary>
    ///     Whether it ends with more HP than it has now.
    /// </summary>
    public bool Gains => Worst > Had;

    /// <summary>
    ///     The HP that it has now and keeps, as a share of its maximum.
    /// </summary>
    public float Kept => Math.Min(Worst, Had);
}

/// <summary>
///     The heart at the end of a line, and the skull in its place. Each change plays once. A gain is a
///     green band over the red, and small crosses rise around the heart while it bobs.
/// </summary>
internal sealed class Heart
{
    /// <summary>
    ///     How long the longest change takes, after which only the slow wave moves.
    /// </summary>
    private const float SETTLED = 1.05f;

    /// <summary>
    ///     How much larger the node is than the slot on each side, for the halves of the heart as they
    ///     fall.
    /// </summary>
    private const float MARGIN = 20f;

    private const float ABOVE = 32f;
    private const float BELOW = 42f;

    private readonly Clock clock;
    private readonly ShaderMaterial material = HeartShader.NewMaterial();

    private readonly ColorRect node = new() { MouseFilter = Control.MouseFilterEnum.Ignore };

    private HeartState? shown;

    /// <summary>
    ///     Adds a heart that shows nothing yet to <paramref name="parent"/>.
    /// </summary>
    public Heart(Node parent)
    {
        node.Material = material;
        parent.AddChild(node);
        clock = new Clock(node, material, SETTLED);
    }

    /// <summary>
    ///     Puts the heart, or the skull, in <paramref name="slot"/>.
    /// </summary>
    public void Place(Rect2 slot)
    {
        float scale = slot.Size.Y / LineLayout.HEART;
        node.Position = new Vector2(slot.Position.X - (MARGIN * scale), slot.GetCenter().Y - (ABOVE * scale));
        node.Size = new Vector2(slot.Size.X + (2f * MARGIN * scale), (ABOVE + BELOW) * scale);
        // The middle of the heart is a little below the middle of its number.
        material.SetShaderParameter("heart", HeartShader.BoxOf(MARGIN * scale, (ABOVE + 1.5f) * scale, slot.Size.Y));
        material.SetShaderParameter("face", new Vector2((MARGIN * scale) + (slot.Size.X / 2f), ABOVE * scale));
    }

    /// <summary>
    ///     Changes to <paramref name="next"/>. The first state after <see cref="Clear"/> changes from the
    ///     HP the creature has.
    /// </summary>
    public void Show(HeartState next)
    {
        if (next == shown)
            return;

        HeartState last = shown ?? new HeartState(next.Had, next.Had, next.Had, 0f);
        shown = next;
        node.Visible = true;
        material.SetShaderParameter("share", new Vector2(last.Kept, next.Kept));
        material.SetShaderParameter("dead", new Vector2(last.Dies ? 1f : 0f, next.Dies ? 1f : 0f));
        material.SetShaderParameter("full", Math.Max(next.Had, next.Worst));
        material.SetShaderParameter("gains", next.Gains ? 1f : 0f);
        material.SetShaderParameter("poison", next.Gains ? 0f : next.Poison);
        material.SetShaderParameter("best", Math.Min(next.Best, next.Had));
        clock.Start();
    }

    /// <summary>
    ///     Hides the heart and forgets what it showed, because the line doesn't end in it.
    /// </summary>
    public void Clear()
    {
        clock.Stop();
        shown = null;
        node.Visible = false;
    }
}

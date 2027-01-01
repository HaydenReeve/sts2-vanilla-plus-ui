using Godot;

using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     The area of the game's that the mouse points at for a creature's health bar. It also covers the
///     line beside or under the bar. The game's power icons go above it, so one that lies on the line
///     still opens its own tooltip.
/// </summary>
internal sealed class HitArea
{
    private readonly NHealthBar bar;
    private readonly Rect2 gameArea;
    private readonly Control hitbox;

    /// <summary>
    ///     Finds the area that the game has for <paramref name="bar"/>, and moves nothing yet.
    /// </summary>
    public HitArea(NHealthBar bar)
    {
        this.bar = bar;
        hitbox = bar.Owner.GetNode<Control>("%HpBarHitbox");
        gameArea = new Rect2(hitbox.Position, hitbox.Size);
    }

    /// <summary>
    ///     Covers <paramref name="area"/>, measured from the corner of the health bar's node.
    /// </summary>
    public void Show(Rect2 area)
    {
        // Among siblings, the mouse finds the last one first, and the power icons come before the bar.
        if (hitbox.GetParent() == bar)
        {
            hitbox.Reparent(bar.Owner);
            bar.Owner.MoveChild(hitbox, 0);
        }

        SetArea(new Rect2(bar.Position + area.Position, area.Size));
    }

    /// <summary>
    ///     Puts the area back where the game has it.
    /// </summary>
    public void PutBack()
    {
        if (hitbox.GetParent() != bar)
            hitbox.Reparent(bar);

        SetArea(gameArea);
    }

    private void SetArea(Rect2 area)
    {
        hitbox.Position = area.Position;
        hitbox.Size = area.Size;
    }
}

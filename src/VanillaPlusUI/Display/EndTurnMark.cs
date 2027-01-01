using System;

using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace VanillaPlusUI.Display;

/// <summary>
///     What ending the turn does to your HP, above the button that ends it: the HP gained or lost, and
///     then the heart with the HP left, or the skull. The heart stands alone when your HP won't
///     change.
/// </summary>
internal sealed class EndTurnMark
{
    private const int FONT = 24;

    /// <summary>
    ///     How many layers the mark goes up to lie on a card. The game puts a hovered card one layer above
    ///     the other cards, the button, and the tooltips.
    /// </summary>
    private const int OVER_CARDS = 2;

    /// <summary>
    ///     How far the middle of the mark is from the button's upper left corner. It is high enough to
    ///     clear the icons of the players who are ready, and the bar that fills while you hold the button.
    /// </summary>
    private static readonly Vector2 middle = new(110f, -35f);

    private readonly NEndTurnButton button;
    private readonly MegaLabel change;
    private readonly Heart heart;
    private readonly MegaLabel hp;
    private readonly MegaLabel mark;
    private Tween? changePop;
    private Tween? hpPop;
    private LineText? shown;

    /// <summary>
    ///     Whether there is HP to show, and the button is on screen. The game slides it off below the
    ///     screen for the enemies' turn, and the mark, which is higher, would stay in view at the edge.
    /// </summary>
    private bool IsShown => shown is not null && button.GlobalPosition.Y < button.GetViewportRect().Size.Y;

    /// <summary>The parent of every node in the mark.</summary>
    public Control Root { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };

    /// <summary>
    ///     Adds an empty mark to <paramref name="button"/>, in the font of <paramref name="like"/>. The
    ///     mark is a child of the button's picture. The game moves the picture when you point at it or
    ///     press it, and darkens it while you can't press it.
    /// </summary>
    public EndTurnMark(NEndTurnButton button, MegaLabel like)
    {
        this.button = button;
        Control picture = button.GetNode<Control>("Visuals/Image");
        Root.Position = picture.GetTransform().AffineInverse() * middle;
        Root.Scale = Vector2.One / picture.Scale;
        picture.AddChild(Root);
        change = Digits.Add(Root, like, FONT);
        heart = new Heart(Root);
        hp = Digits.Add(Root, like, FONT);
        Digits.SetSize(hp, FONT, Line.HEART_OUTLINE);
        hp.AddThemeColorOverride(ThemeConstants.Label.FontShadowColor, Colors.Transparent);
        mark = Digits.AddMark(Root, like, FONT);

        SceneTree tree = button.GetTree();
        Action onFrame = () => ModEntry.Failsafe.Run(Follow);
        tree.ProcessFrame += onFrame;
        Root.TreeExiting += () => tree.ProcessFrame -= onFrame;
    }

    /// <summary>
    ///     Shows the HP in <paramref name="next"/>, which is your line, or nothing when it is
    ///     <see langword="null"/>.
    /// </summary>
    public void Show(LineText? next)
    {
        if (next == shown)
            return;

        LineText? last = shown;
        shown = next;
        Root.Visible = IsShown;

        if (next is null)
        {
            heart.Clear();
            return;
        }

        Arrange(next);
        heart.Show(next.Heart);
        mark.Visible = next.InDoubt;
        hp.Material = next.Loss < 0 ? Pulse.Number : null;
        Line.Tint(change, FONT, next.HpChange, ref changePop, last?.Loss != next.Loss);
        Line.Tint(hp, FONT, next.HpChange, ref hpPop, last?.HpLeft != next.HpLeft);
    }

    /// <summary>
    ///     Returns where the change starts, where the heart is, and where the question mark starts, from
    ///     <see cref="middle"/>. The change and the heart are centred together. The centring ignores the
    ///     question mark, so adding it moves neither.
    /// </summary>
    /// <param name="change">
    ///     How wide the change is. It is 0 when there is none.
    /// </param>
    /// <param name="hp">How wide the HP left is.</param>
    public static (float Change, Rect2 Heart, float Mark) Arrange(float change, float hp)
    {
        const float PAST_CHANGE = 7f;

        float past = change > 0f ? change + PAST_CHANGE : 0f;
        Rect2 heart = LineLayout.HeartAt(0f, 0f, hp, LineLayout.HEART);
        float left = (past + heart.Size.X) / -2f;
        heart.Position += new Vector2(left + past, 0f);
        return (left, heart, heart.End.X + LineLayout.MARK_GAP);
    }

    private void Arrange(LineText text)
    {
        hp.Text = text.Heart.Dies ? "" : $"{text.HpLeft}";
        float width = Digits.WidthOf(hp, hp.Text, FONT);
        change.Text = text.Loss == 0 ? "" : TipText.Signed(-text.Loss);
        (float from, Rect2 slot, float past) = Arrange(
            text.Loss == 0 ? 0f : Digits.WidthOf(change, change.Text, FONT),
            width
        );

        Digits.Place(change, from, 0f, FONT);
        heart.Place(slot);
        Digits.Place(hp, slot.GetCenter().X - (width / 2f), slot.GetCenter().Y, FONT);
        Digits.Place(mark, past, 0f, FONT);
    }

    /// <summary>
    ///     Hides the mark while the button is away, and lifts it over a held or hovered card at the right
    ///     end of the hand. A card further left can't reach the mark, but its tooltips go to its right and
    ///     can. The mark stays under those tooltips, under every screen over the fight, and under a choice
    ///     from the hand.
    /// </summary>
    private void Follow()
    {
        Root.Visible = IsShown;
        NPlayerHand hand = NPlayerHand.Instance!;
        bool isReached = hand.InCardPlay
            || (hand.FocusedHolder is
                    { } holder
                && HoverTip.GetHoverTipAlignment(holder) == HoverTipAlignment.Left);
        bool isLifted = isReached
            && !hand.IsInCardSelection
            && ActiveScreenContext.Instance.IsCurrent(NCombatRoom.Instance!);
        Root.ZIndex = isLifted ? OVER_CARDS : 0;
    }
}

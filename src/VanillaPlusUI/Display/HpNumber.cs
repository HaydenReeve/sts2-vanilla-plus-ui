using Godot;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace VanillaPlusUI.Display;

/// <summary>
///     The game's own HP number, moved from the middle of the bar to above its left end. In the co-op
///     list a name is above the bar, so the number stays in the middle, and its outline darkens where
///     the HP that is lost begins.
/// </summary>
internal sealed class HpNumber
{
    private const int FONT = 24;
    private const float LEFT = 7.5f;

    /// <summary>
    ///     How far above the top of the bar the middle of the digits is.
    /// </summary>
    private const float UP = 11f;

    /// <summary>
    ///     How many layers above the creature the number is. A picture that another mod lays on a creature
    ///     is one above it. The game draws a whole fight ten layers under its cards, its menus, and its
    ///     tooltips, so they still cover the number.
    /// </summary>
    private const int LAYERS = 2;

    /// <summary>
    ///     How far the point of the bar's fill reaches for each pixel of its height, so that the outline
    ///     changes along the same slant.
    /// </summary>
    private const float SLANT = 5f / 4.5f;

    private static readonly Color blockOutline = new("1B3045");

    private static readonly Shader shader = new()
    {
        Code = """
               shader_type canvas_item;

               // The outline the game draws, and its two tones over the HP that stays and the HP that goes.
               uniform vec3 outline;
               uniform vec3 kept;
               uniform vec3 gone;
               // Where the tones meet, on the middle line of the bar.
               uniform vec2 meet;
               uniform float slant;

               varying vec2 at;

               void vertex() {
                   at = VERTEX;
               }

               void fragment() {
                   if (distance(COLOR.rgb, outline) < 0.02) {
                       float beyond = at.x + slant * abs(at.y - meet.y) - meet.x;
                       COLOR.rgb = mix(kept, gone, smoothstep(-0.5, 0.5, beyond));
                   }
               }
               """,
    };

    private readonly Vector2 gameOffsets;
    private readonly bool listed;
    private readonly ShaderMaterial? material;
    private readonly MegaLabel number;

    /// <summary>
    ///     Takes over the game's <paramref name="number"/> on a bar. <paramref name="listed"/> says that
    ///     the bar is in the co-op list.
    /// </summary>
    public HpNumber(MegaLabel number, bool listed)
    {
        this.listed = listed;
        this.number = number;
        gameOffsets = new Vector2(number.OffsetLeft, number.OffsetTop);
        if (listed)
            material = new ShaderMaterial { Shader = shader };
    }

    /// <summary>
    ///     Puts the number in its place. In the co-op list, <paramref name="keptTo"/> is where the HP that
    ///     stays ends on the bar, or <see langword="null"/> when none goes or none stays.
    /// </summary>
    public void Show(float? keptTo)
    {
        if (!listed)
        {
            number.HorizontalAlignment = HorizontalAlignment.Left;
            // Out of a fight, as in the bestiary, there is no room under the tooltips.
            number.ZIndex = NCombatRoom.Instance?.SceneContainer.IsAncestorOf(number) == true ? LAYERS : 0;
            // The label centres its line of text, and the middle of the digits is a little off the middle of that.
            float line = number.GetThemeFont(ThemeConstants.Label.Font).GetHeight(FONT);
            float height = (number.OffsetBottom - number.OffsetTop) + ((Control)number.GetParent()).Size.Y;
            SetOffsets(new Vector2(LEFT, -UP - ((height - line) / 2f) - Digits.MiddleOf(number, FONT)));
            return;
        }

        number.Material = keptTo is null ? null : material;
        if (keptTo is not
            { } end)
            return;

        Color outline = number.GetThemeColor(ThemeConstants.Label.FontOutlineColor);
        bool block = outline == blockOutline;
        material!.SetShaderParameter("outline", ToVector(outline));
        material.SetShaderParameter("kept", ToVector(block ? new Color("25527D") : outline));
        material.SetShaderParameter("gone", ToVector(new Color(block ? "0B121B" : "2B090B")));
        material.SetShaderParameter("meet", new Vector2(end - number.Position.X, number.Size.Y / 2f));
        material.SetShaderParameter("slant", SLANT);
    }

    /// <summary>
    ///     Puts the number back where the game has it.
    /// </summary>
    public void PutBack()
    {
        number.Material = null;
        number.ZIndex = 0;
        number.HorizontalAlignment = HorizontalAlignment.Center;
        SetOffsets(gameOffsets);
    }

    private static Vector3 ToVector(Color color)
    {
        return new Vector3(color.R, color.G, color.B);
    }

    private void SetOffsets(Vector2 offsets)
    {
        number.OffsetBottom += offsets.Y - number.OffsetTop;
        number.OffsetTop = offsets.Y;
        number.OffsetLeft = offsets.X;
    }
}

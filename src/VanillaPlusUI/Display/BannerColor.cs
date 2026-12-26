using System;

using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     The colour that the game gives a card's banner and the border of its picture.
/// </summary>
internal static class BannerColor
{
    /// <summary>
    ///     The colour of the game's picture border before the material of a card's banner turns it.
    /// </summary>
    private static readonly Color untinted = new(0.376f, 0.757f, 0.78f);

    /// <summary>
    ///     Returns that colour once the game's banner material has turned its hue by
    ///     <paramref name="h"/>, and scaled its colour by <paramref name="s"/> and its light by
    ///     <paramref name="v"/>.
    /// </summary>
    public static Color Of(float h, float s, float v)
    {
        // The game turns the hue of a colour split as television does: one part light, and two parts colour.
        float light = (0.2989f * untinted.R) + (0.5870f * untinted.G) + (0.1140f * untinted.B);
        float first = (0.5959f * untinted.R) - (0.2774f * untinted.G) - (0.3216f * untinted.B);
        float second = (0.2115f * untinted.R) - (0.5229f * untinted.G) + (0.3114f * untinted.B);
        (float sin, float cos) = MathF.SinCos((1f - h) * MathF.Tau);
        (first, second) = (((first * cos) - (second * sin)) * s * v, ((first * sin) + (second * cos)) * s * v);
        light *= v;
        return new Color(
            Math.Clamp(light + (0.956f * first) + (0.619f * second), 0f, 1f),
            Math.Clamp(light - (0.272f * first) - (0.647f * second), 0f, 1f),
            Math.Clamp(light - (1.106f * first) + (1.703f * second), 0f, 1f)
        );
    }
}

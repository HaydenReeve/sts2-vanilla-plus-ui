using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     Moves a question mark up and down at the slow pace of an enemy's intent, and sways it a
///     little. The graphics card does it from its own clock, so it costs the game nothing.
/// </summary>
internal static class Bob
{
    /// <summary>
    ///     How far behind the last mark each new one is, in seconds, so that no two move together.
    /// </summary>
    private const float APART = 0.73f;

    /// <summary>The length of one cycle, in seconds.</summary>
    private const float CYCLE = 2f;

    /// <summary>
    ///     How far a mark is turned at rest, in degrees.
    /// </summary>
    private const float TURNED = 9f;

    private static readonly Shader shader = new()
    {
        Code = """
               shader_type canvas_item;

               // The middle of the mark, how far it is turned at rest, how far it moves, and where in its cycle it is.
               uniform vec2 middle;
               uniform float turned;
               uniform float rise;
               uniform float late;

               void vertex() {
                   float at = (TIME + late) * PI;
                   float turn = turned + radians(4.0) * sin(at - 0.9);
                   vec2 from = VERTEX - middle;
                   VERTEX = middle + vec2(from.x * cos(turn) - from.y * sin(turn), from.x * sin(turn) + from.y * cos(turn));
                   VERTEX.y -= rise * sin(at);
               }
               """,
    };

    private static int made;

    /// <summary>
    ///     Returns the material of a new mark in a font of <paramref name="size"/>, whose middle is at
    ///     <paramref name="middle"/>. It is turned to the left or, when <paramref name="right"/> is set,
    ///     to the right.
    /// </summary>
    public static ShaderMaterial NewMaterial(Vector2 middle, int size, bool right)
    {
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("middle", middle);
        material.SetShaderParameter("turned", Mathf.DegToRad(right ? TURNED : -TURNED));
        material.SetShaderParameter("rise", size / 16f);
        material.SetShaderParameter("late", (made++ * APART) % CYCLE);
        return material;
    }
}

using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     The slow pulse of the HP that a round gives, at the pace of an enemy's intent. The graphics
///     card does it from its own clock, so it costs the game nothing.
/// </summary>
internal static class Pulse
{
    /// <summary>
    ///     The functions that a shader needs for it: how strong the glow is, from 0 to 1, and how far down
    ///     the heart and its number are.
    /// </summary>
    public const string CODE = """
                               float pulse() {
                                   return abs(sin(TIME * PI / 2.0));
                               }

                               float bob() {
                                   return 1.6 - 3.2 * pulse();
                               }
                               """;

    /// <summary>
    ///     Moves the number on the heart as the heart moves.
    /// </summary>
    public static readonly ShaderMaterial Number = new()
    {
        Shader = new Shader
        {
            Code = $$"""
                     shader_type canvas_item;

                     {{CODE}}

                     void vertex() {
                         VERTEX.y += bob();
                     }
                     """,
        },
    };
}

using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     How the HP that a round gives looks in the heart and on the bar. It has the green and the pale
///     crosses of the game's own healing, and pulses at the pace of an enemy's intent. The graphics
///     card runs it from its own clock, so no game code runs for it.
/// </summary>
internal static class Pulse
{
    /// <summary>
    ///     What a shader needs for it: the colours of a cross and of a lit edge, and the strength of the
    ///     pulse from 0 to 1. It also has the green at this moment, and how far down the heart and its
    ///     number are.
    /// </summary>
    public const string CODE = """
                               const vec3 CROSS = vec3(1.0, 0.965, 0.733);
                               const vec3 HEALED_LIGHT = vec3(0.80, 1.0, 0.75);

                               float pulse() {
                                   return abs(sin(TIME * PI / 2.0));
                               }

                               vec3 healed() {
                                   return mix(vec3(0.18, 0.72, 0.48), vec3(0.53, 0.86, 0.42), 0.35 + 0.35 * pulse());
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

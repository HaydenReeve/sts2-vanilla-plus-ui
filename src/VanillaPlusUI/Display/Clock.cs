using Godot;

namespace VanillaPlusUI.Display;

/// <summary>
///     Runs the <c>since</c> of a shader, the seconds since the last change, until everything that
///     changed has settled. After that it costs nothing.
/// </summary>
internal sealed class Clock(CanvasItem node, ShaderMaterial material, float settled)
{
    private Tween? tween;

    /// <summary>Plays the change from its start.</summary>
    public void Start()
    {
        Stop();
        if (!Motion.Plays || !node.IsVisibleInTree())
            return;

        material.SetShaderParameter("since", 0f);
        tween = node.CreateTween();
        tween.TweenProperty(material, "shader_parameter/since", settled, settled);
    }

    /// <summary>Goes straight to the end of the change.</summary>
    public void Stop()
    {
        tween?.Kill();
        material.SetShaderParameter("since", settled);
    }
}

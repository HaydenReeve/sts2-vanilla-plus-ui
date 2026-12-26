using System.Globalization;
using System.Reflection;

namespace VanillaPlusUI.Core;

/// <summary>
///     Stands in for one of the game's objects behind an interface. It gives an answer of its own to
///     one method, and passes every other call to the real object.
/// </summary>
public class StandIn : DispatchProxy
{
    private object answer = null!;
    private string answered = string.Empty;
    private object real = null!;

    /// <summary>
    ///     Returns a stand-in for <paramref name="real"/> whose <paramref name="method"/> always returns
    ///     <paramref name="answer"/>.
    /// </summary>
    public static T For<T>(T real, string method, object answer) where T : class
    {
        T standIn = Create<T, StandIn>();
        StandIn state = (StandIn)(object)standIn;
        state.real = real;
        state.answered = method;
        state.answer = answer;
        return standIn;
    }

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        return targetMethod!.Name == answered
            ? answer
            : targetMethod.Invoke(real, BindingFlags.DoNotWrapExceptions, null, args, CultureInfo.InvariantCulture);
    }
}

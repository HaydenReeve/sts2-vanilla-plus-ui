using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

// Only the serializer calls some of these getters.
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace VanillaPlusUI.Core.Reports;

/// <summary>What an error did to the mod.</summary>
public enum ErrorEffect
{
    /// <summary>
    ///     The mod went on without a part of its work.
    /// </summary>
    Skipped,

    /// <summary>
    ///     The mod is off until the player switches it on again.
    /// </summary>
    SwitchedOff,

    /// <summary>The mod didn't finish loading.</summary>
    NotLoaded,

    /// <summary>
    ///     The game ended during the mod's work. The mod may not be the cause.
    /// </summary>
    EndedDuring,
}

/// <summary>
///     The kind of an error in the mod and its place in the code. It has no field for the error's
///     message, which can hold a player's name or the path of a file.
/// </summary>
public sealed record ErrorReport
{
    /// <summary>
    ///     The most types of exceptions, and the most lines of the stack.
    /// </summary>
    private const int MOST_LINES = 30;

    /// <summary>
    ///     The assemblies whose types and methods a report names. It names those of .NET too.
    /// </summary>
    private static readonly string[] known = ["VanillaPlusUI", "VanillaPlusUI.Core", "sts2", "GodotSharp", "0Harmony"];

    private static readonly string? dotNet = Path.GetDirectoryName(typeof(object).Assembly.Location);

    /// <summary>
    ///     The version of this format. It goes up when a field changes its meaning or goes away.
    /// </summary>
    public int SchemaVersion => 1;

    /// <summary>The version of this mod.</summary>
    public string? ModVersion { get; init; }

    /// <summary>The version of the game.</summary>
    public string? GameVersion { get; init; }

    /// <summary>What it did to the mod.</summary>
    public required ErrorEffect Effect { get; init; }

    /// <summary>
    ///     The mod's name for the work in progress.
    /// </summary>
    public string? During { get; init; }

    /// <summary>
    ///     The type of the exception, then of each one inside it.
    /// </summary>
    public IReadOnlyList<string>? Errors { get; init; }

    /// <summary>
    ///     Where the exceptions came from. The innermost one is first, and so is the nearest method of
    ///     each. A line is a method with the position in its code, <c>mod:</c> with the name of another
    ///     mod's assembly, or <c>unknown</c>.
    /// </summary>
    public IReadOnlyList<string>? Stack { get; init; }

    /// <summary>
    ///     Returns the report of <paramref name="error"/>. <paramref name="methodOf"/> finds the method of
    ///     a line of its stack.
    /// </summary>
    public static ErrorReport Of(
        Exception error,
        ErrorEffect effect,
        string? during,
        Func<StackFrame, MethodBase?> methodOf
    )
    {
        List<Exception> chain = [];
        for (Exception? at = error; at is not null; at = at.InnerException)
            chain.Add(at);

        return new ErrorReport
        {
            Effect = effect,
            During = during,
            Errors = chain.Take(MOST_LINES).Select(e => NameOf(e.GetType())).ToList(),
            Stack = chain
                .AsEnumerable()
                .Reverse()
                .SelectMany(e => new StackTrace(e).GetFrames())
                .Take(MOST_LINES)
                .Select(Line)
                .ToList(),
        };

        string Line(StackFrame frame)
        {
            // Code made at run time can have any name, and belongs to no type.
            if (methodOf(frame) is not
                {
                    DeclaringType:
                    { } type,
                } method)
                return "unknown";

            return IsKnown(type.Assembly) ? $"{NameOf(type)}.{method.Name}{Position(frame)}" : NameOf(type);
        }
    }

    /// <summary>
    ///     Returns where <paramref name="frame"/> is in its method. .NET can't tell in a patched one.
    /// </summary>
    private static string Position(StackFrame frame)
    {
        return frame.GetILOffset() is >= 0 and var at ? $"+{at}" : "";
    }

    /// <summary>
    ///     Returns the report as one line of JSON.
    /// </summary>
    public string ToJson()
    {
        return ReportJson.Write(this);
    }

    private static string NameOf(Type type)
    {
        // The full name of a List<X> also contains the name of X, which can be another mod's.
        return IsKnown(type.Assembly)
            ? (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName!
            : $"mod:{type.Assembly.GetName().Name}";
    }

    private static bool IsKnown(Assembly code)
    {
        return known.Contains(code.GetName().Name)
            || (code.Location.Length > 0 && Path.GetDirectoryName(code.Location) == dotNet);
    }
}

using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

using Xunit;

// The game keeps its fight in static state, so only one test can run at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Finds the game's own assemblies in the <c>Sts2GameCodeDir</c> folder the tests were built with,
///     or in <c>Sts2GameDir</c> when that isn't set. It loads them from there and never writes to it.
/// </summary>
internal static class GameFolder
{
    private static readonly string assemblies = Path.Combine(
        typeof(GameFolder)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "Sts2GameCodeDir")
            .Value
        ?? string.Empty,
        "data_sts2_windows_x86_64"
    );

    /// <summary>
    ///     Why the tests can't run, or <see langword="null"/> when they can.
    /// </summary>
    public static string? Missing { get; } = File.Exists(Path.Combine(assemblies, "sts2.dll"))
        ? null
        : "No game is set. Set Sts2GameCodeDir in Directory.Build.user.props to a folder with the game in it.";

    [ModuleInitializer]
    internal static void Resolve()
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string path = Path.Combine(assemblies, $"{name.Name}.dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }
}

/// <summary>
///     A test that runs the game's own code, and is skipped without a game folder. Keep the game's
///     types out of its parameters and its class's fields, so the test can still be listed without the
///     game.
/// </summary>
internal sealed class GameFactAttribute : FactAttribute
{
    public GameFactAttribute()
    {
        Skip = GameFolder.Missing;
    }
}

/// <inheritdoc cref="GameFactAttribute"/>
internal sealed class GameTheoryAttribute : TheoryAttribute
{
    public GameTheoryAttribute()
    {
        Skip = GameFolder.Missing;
    }
}

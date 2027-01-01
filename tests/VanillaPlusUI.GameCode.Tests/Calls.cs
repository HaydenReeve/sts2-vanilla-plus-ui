using System;

using HarmonyLib;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Counts the calls of one method, for a test of how much work something takes. Only one can count
///     at a time.
/// </summary>
internal sealed class Calls : IDisposable
{
    private static int made;

    private readonly Harmony harmony = new("VanillaPlusUI.GameCode.Tests.Calls");

    /// <summary>
    ///     Starts to count the calls of <paramref name="method"/> of <paramref name="type"/>.
    /// </summary>
    public Calls(Type type, string method)
    {
        harmony.Patch(AccessTools.Method(type, method), new HarmonyMethod(typeof(Calls), nameof(Count)));
    }

    /// <summary>
    ///     How many calls there have been since this was last set.
    /// </summary>
    public int Made
    {
        get => made;
        set => made = value;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
    }

    private static void Count()
    {
        made++;
    }
}

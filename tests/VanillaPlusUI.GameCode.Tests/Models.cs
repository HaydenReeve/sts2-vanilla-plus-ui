using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Lists the game's own models, without the ones it made for its own tests.
/// </summary>
internal static class Models
{
    /// <summary>
    ///     Returns every type of <typeparamref name="T"/> a player can meet, by name.
    /// </summary>
    public static IReadOnlyList<Type> All<T>() where T : AbstractModel
    {
        return typeof(T)
            .Assembly.GetTypes()
            .Where(t => !t.IsAbstract
                && t.IsAssignableTo(typeof(T))
                && t.Namespace?.EndsWith(".Mocks", StringComparison.Ordinal) != true
            )
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
    }
}

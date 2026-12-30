using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Tells the mods that change gameplay from those whose manifest says they don't, which never
///     change a forecast. Code that belongs to no mod it can find counts as a mod that does.
/// </summary>
internal static class GameplayMods
{
    private static readonly ConcurrentDictionary<Assembly, Entry?> owners = new();

    /// <summary>
    ///     The assemblies that the log has already named as belonging to no mod.
    /// </summary>
    private static readonly ConcurrentDictionary<Assembly, bool> strangers = new();

    private static IReadOnlyList<Entry> mods = [];

    /// <summary>
    ///     Whether something that belongs to no mod has patched the game, which takes far longer to find
    ///     out than a frame has.
    /// </summary>
    private static Task<bool> search = Task.FromResult(false);

    /// <summary>
    ///     Whether anything here may change gameplay. When nothing does, the patches don't need a
    ///     look.
    /// </summary>
    public static bool Any { get; private set; }

    /// <summary>The mods that say they change gameplay, or don't say.</summary>
    public static IEnumerable<Mod> Changing => mods.Where(m => m.ChangesGameplay).Select(m => m.Mod);

    private static bool AnyListed => mods.Any(m => m.ChangesGameplay);

    /// <summary>
    ///     Reads the game's list of mods again, and returns whether it has changed. When no mod there
    ///     changes gameplay, a background thread looks for patches that belong to none of them, and
    ///     <see cref="Settle"/> takes in what it finds.
    /// </summary>
    public static bool Refresh()
    {
        List<Entry> now = ModManager
            .Mods.Where(m => m.state is ModLoadState.Loaded or ModLoadState.Failed)
            .Select(m => new Entry(m, m.manifest?.affectsGameplay ?? true, m.assemblies.Count))
            .ToList();
        bool changed = !now.SequenceEqual(mods);

        if (changed)
        {
            mods = now;
            owners.Clear();
        }

        Any |= AnyListed;
        search = AnyListed ? Task.FromResult(false) : Task.Run(HasStranger);
        return changed;
    }

    /// <summary>
    ///     Brings <see cref="Any"/> up to date, and returns whether it has changed. It waits for the
    ///     search that <see cref="Refresh"/> started, which is over long before a fight's first turn.
    /// </summary>
    public static bool Settle()
    {
        bool had = Any;
        Any = AnyListed || search.Result;
        return Any != had;
    }

    /// <summary>
    ///     Logs which mods change gameplay, for the start of a run. It waits for the search, so call it on
    ///     a background thread.
    /// </summary>
    public static void Announce()
    {
        string names = string.Join(", ", Changing.Select(NameOf));
        Log.Info(
            $"[VanillaPlusUI] {(names.Length > 0 ? $"Mods that change gameplay: {names}." : search.Result ? "No loaded mod says it changes gameplay, but a patch that belongs to no mod counts as one that does." : "No mod that changes gameplay is loaded, so no patch is checked.")}"
        );
    }

    /// <summary>
    ///     Whether <paramref name="patch"/> counts as a change to gameplay.
    /// </summary>
    public static bool Counts(MethodInfo patch)
    {
        Assembly code = patch.Module.Assembly;
        if (code == typeof(GameplayMods).Assembly)
            return false;

        if (OwnerOf(code) is
            { } owner)
            return owner.ChangesGameplay;

        if (strangers.TryAdd(code, true))
        {
            Log.Warn(
                $"[VanillaPlusUI] Can't tell which mod owns the patch {patch.DeclaringType?.Name}.{patch.Name} from {code.GetName().Name}, so its patches count as changes to gameplay."
            );
        }

        return true;
    }

    /// <summary>
    ///     Whether <paramref name="type"/> belongs to a mod that doesn't change gameplay.
    /// </summary>
    public static bool IsCosmetic(Type type)
    {
        return type.Assembly != typeof(AbstractModel).Assembly
            && OwnerOf(type.Assembly) is
            {
                ChangesGameplay: false,
            };
    }

    /// <summary>
    ///     Whether <paramref name="type"/> belongs to a mod that changes gameplay.
    /// </summary>
    public static bool ChangesGameplay(Type type)
    {
        return OwnerOf(type.Assembly) is
        {
            ChangesGameplay: true,
        };
    }

    /// <summary>
    ///     Returns the name of the mod that <paramref name="code"/> belongs to, or its own when that isn't
    ///     known.
    /// </summary>
    public static string NameOf(Assembly code)
    {
        return OwnerOf(code) is
            { } owner
            ? NameOf(owner.Mod)
            : $"{code.GetName().Name}, which belongs to no known mod";
    }

    private static string NameOf(Mod mod)
    {
        return mod.manifest?.name ?? mod.manifest?.id ?? mod.path;
    }

    private static Entry? OwnerOf(Assembly code)
    {
        return owners.GetOrAdd(
            code,
            static code => mods.FirstOrDefault(m => m.Mod.assemblies.Contains(code))
                // A mod can load more of its own files than it tells the game about.
                ?? mods.FirstOrDefault(m => IsInside(code.Location, m.Mod.path))
        );
    }

    private static bool IsInside(string file, string folder)
    {
        return file.Length > 0
            && Path
                .GetFullPath(file)
                .StartsWith(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase
                );
    }

    /// <summary>
    ///     Whether something that belongs to no mod has patched the game.
    /// </summary>
    private static bool HasStranger()
    {
        return Harmony
            .GetAllPatchedMethods()
            .ToList()
            .Where(m => m.DeclaringType?.Assembly == typeof(AbstractModel).Assembly)
            .Select(Harmony.GetPatchInfo)
            .SelectMany(p => p.Prefixes.Concat(p.Postfixes).Concat(p.Transpilers).Concat(p.Finalizers))
            .Any(p => Counts(p.PatchMethod));
    }

    /// <summary>
    ///     A mod that is running, and how many <paramref name="Assemblies"/> the game knew of when this
    ///     was read.
    /// </summary>
    private sealed record Entry(Mod Mod, bool ChangesGameplay, int Assemblies);
}

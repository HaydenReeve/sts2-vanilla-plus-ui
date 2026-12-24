using System;
using System.Collections.Generic;
using System.Linq;

namespace VanillaPlusUI.Core.Display;

/// <summary>
///     Things that are slow to make, such as labels, kept and handed out again each time a picture is
///     drawn. They come in the same order each time, so one that says the same needs no change.
/// </summary>
public sealed class Reused<T>
{
    private readonly List<T> all = [];
    private readonly Func<T> make;
    private int taken;

    /// <summary>
    ///     What the picture hasn't taken, which is left over from a larger one.
    /// </summary>
    public IEnumerable<T> Spare => all.Skip(taken);

    /// <summary>
    ///     Makes <paramref name="ready"/> of them now with <paramref name="make"/>, and more only when a
    ///     picture needs them.
    /// </summary>
    public Reused(Func<T> make, int ready)
    {
        this.make = make;
        while (all.Count < ready)
            all.Add(make());
    }

    /// <summary>Starts a new picture.</summary>
    public void Restart()
    {
        taken = 0;
    }

    /// <summary>Returns the next one.</summary>
    public T Take()
    {
        if (taken == all.Count)
            all.Add(make());

        return all[taken++];
    }
}

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Reads things on a background thread, each once and one after another, so that no frame has to
///     wait for it. Ask from one thread only.
/// </summary>
/// <param name="read">
///     Reads one thing, and keeps what it finds where any thread can get it. When it fails, whoever
///     needs the thing reads it again and meets the same error.
/// </param>
public sealed class ReadAhead<T>(Action<T> read)
{
    private readonly HashSet<T> asked = new();
    private Task work = Task.CompletedTask;

    /// <summary>
    ///     Whether everything that was ever asked for has been read, <paramref name="things"/> included.
    ///     It starts to read those that are new, and never waits.
    /// </summary>
    public bool Has(IReadOnlyList<T> things)
    {
        List<T>? added = null;

        for (int i = 0; i < things.Count; i++)
        {
            if (asked.Add(things[i]))
                (added ??= new List<T>()).Add(things[i]);
        }

        if (added is not null)
            work = work.ContinueWith(Read, added, TaskScheduler.Default);

        return work.IsCompleted;
    }

    /// <summary>
    ///     Forgets what has been read, so that asking for it reads it again.
    /// </summary>
    public void Forget()
    {
        asked.Clear();
    }

    private void Read(Task before, object? things)
    {
        foreach (T thing in (List<T>)things!)
        {
            try
            {
                read(thing);
            }
            catch (Exception)
            {
                // The one that needs it reads it again, where the error can be handled.
            }
        }
    }
}

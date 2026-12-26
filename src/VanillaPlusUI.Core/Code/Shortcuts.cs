using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Lets a <see cref="CodeTracer"/> pass by the calls that return nothing and only keep notes, such as
///     those that build what a mod shows, and most of what such calls make themselves. It remembers which
///     of the notes the rest of the code turned out to need. Traces that share one learn from each other.
/// </summary>
public sealed class Shortcuts
{
    /// <summary>
    ///     The fields that a call passed by may have written to.
    /// </summary>
    private readonly HashSet<FieldInfo> doubtful = [];

    private readonly HashSet<FieldInfo> needed = [];

    /// <summary>
    ///     The first of the <see cref="doubtful"/> fields that the last trace read. Much of what it read
    ///     after that, it only looked at because it didn't know this one.
    /// </summary>
    private FieldInfo? missed;

    /// <summary>
    ///     Whether a trace has passed by a call that returns something.
    /// </summary>
    private bool lacksResults;

    private bool needsResults;

    /// <summary>
    ///     Whether traces can come to another answer from here on, because they follow more. That is each
    ///     call that can write a note which the last trace read without knowing it, or else, once, each
    ///     call that returns something.
    /// </summary>
    public bool CanLookCloser()
    {
        if (missed is not null && needed.Add(missed))
            return true;

        if (needsResults || !lacksResults)
            return false;

        return needsResults = true;
    }

    /// <summary>
    ///     Starts another trace.
    /// </summary>
    internal void Start()
    {
        missed = null;
    }

    /// <summary>
    ///     Whether the trace can pass by a call that may only write to <paramref name="notes"/>.
    /// </summary>
    internal bool Allow(IReadOnlyCollection<FieldInfo> notes)
    {
        if (notes.Any(needed.Contains))
            return false;

        doubtful.UnionWith(notes);
        return true;
    }

    /// <summary>
    ///     Whether the trace can pass by a call that may write to <paramref name="notes"/> and returns
    ///     something to code that only keeps notes, which then doesn't know what. One that writes nothing
    ///     is most often short, and what it returns is the point of it.
    /// </summary>
    internal bool AllowUnknown(IReadOnlyCollection<FieldInfo> notes)
    {
        if (needsResults || notes.Count == 0 || !Allow(notes))
            return false;

        return lacksResults = true;
    }

    /// <summary>
    ///     Notes that the code reads <paramref name="field"/> after something has written to it.
    /// </summary>
    internal void Read(FieldInfo field)
    {
        if (missed is null && doubtful.Contains(field) && !needed.Contains(field))
            missed = field;
    }
}

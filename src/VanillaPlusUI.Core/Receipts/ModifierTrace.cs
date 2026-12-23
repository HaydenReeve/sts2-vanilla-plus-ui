using System;
using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Finds what each listener does to an amount by running the game's own calculation several times,
///     each time cut short after a different listener. The result after a listener, less the result
///     before it, is what the listener did, so no rule of the game's is written again here.
/// </summary>
/// <remarks>
///     The calculation walks its listeners once for each kind of modifier, so the cut counts listeners
///     over every walk. A mod that changes the calculation itself, with no listener, shows as a first
///     modifier with no source.
/// </remarks>
/// <typeparam name="T">The game's type for a listener.</typeparam>
public sealed class ModifierTrace<T> where T : class
{
    private int cut;
    private T? last;
    private int walked;

    /// <summary>
    ///     Returns <paramref name="listeners"/> for the calculation to walk, as far as the cut allows.
    /// </summary>
    public IEnumerable<T> Cut(IReadOnlyList<T> listeners)
    {
        foreach (T listener in listeners)
        {
            if (walked == cut)
                yield break;

            walked++;
            last = listener;
            yield return listener;
        }
    }

    /// <summary>
    ///     Returns what each listener did to <paramref name="amount"/>, in the order they did it.
    ///     <paramref name="calculate"/> runs the calculation over listeners from <see cref="Cut"/>, and
    ///     returns the result with how many modifiers the game counted. <paramref name="name"/> gives a
    ///     listener's identifier and the creature that holds it.
    /// </summary>
    public IReadOnlyList<Modifier> Read(
        decimal amount,
        Func<(decimal Result, int Count)> calculate,
        Func<T, (string Source, CreatureId? Owner)> name
    )
    {
        (decimal Result, int Count) whole = After(int.MaxValue);
        int length = walked;
        (decimal Result, int Count) none = After(0);

        List<Modifier> found = [];
        if (none.Result != amount)
            found.Add(new Modifier(null, null, amount, none.Result));

        Search(0, none, length, whole);
        return found;

        (decimal Result, int Count) After(int listeners)
        {
            cut = listeners;
            walked = 0;
            return calculate();
        }

        // Most listeners change nothing, so this halves the walk and skips each part that nothing changed.
        // The count tells a part where two modifiers cancel out from one that nothing changed.
        void Search(int from, (decimal Result, int Count) before, int to, (decimal Result, int Count) after)
        {
            if (before == after)
                return;

            if (to - from > 1)
            {
                int middle = from + ((to - from) / 2);
                (decimal Result, int Count) between = After(middle);
                Search(from, before, middle, between);
                Search(middle, between, to, after);
                return;
            }

            if (before.Result == after.Result)
                return;

            After(to);
            (string source, CreatureId? owner) = name(last!);
            found.Add(new Modifier(source, owner, before.Result, after.Result));
        }
    }
}

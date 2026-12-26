using System;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     How a creature that has died would have fared for the rest of the round, had it stood.
/// </summary>
/// <param name="Overkill">
///     How much more HP it needed at the worst point so far. With that much it still dies, and with
///     one more it lives.
/// </param>
/// <param name="Hp">
///     The HP it would have by now, below zero for each point it is short.
/// </param>
internal readonly record struct Aftermath(int Overkill, int Hp)
{
    /// <summary>
    ///     Returns the aftermath of <paramref name="lost"/> more HP lost. The creature needs more than
    ///     <paramref name="above"/> HP then, as when Doom counts it.
    /// </summary>
    public Aftermath After(int lost, int above = 0)
    {
        return new Aftermath(Math.Max(Overkill, above - (Hp - lost)), Hp - lost);
    }
}

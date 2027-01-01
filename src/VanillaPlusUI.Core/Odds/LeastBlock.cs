using System;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     Looks for the least Block that a creature needs on top of its own to live through the round.
///     Each trial forecasts the round with more Block, and passes the HP that the creature ends on to
///     <see cref="Tell"/>. A right guess takes two trials at most, and so does a creature that no
///     Block saves. More Block can do worse than less, as when Reflect kills an enemy and that makes
///     another one stronger. The search looks closest to the guess first, and can end on more than the
///     least then.
/// </summary>
/// <param name="guess">
///     The Block to try first, which is above zero. One more than <see cref="HpOutcome.Overkill"/> is
///     right unless something changes the hits on their way.
/// </param>
public sealed class LeastBlock(int guess)
{
    /// <summary>
    ///     Stands in for endless Block. No Block can save a creature that dies with this much.
    /// </summary>
    public const int ENDLESS = 9999;

    private readonly int first = guess;

    private (int Block, int Hp)? enough;

    /// <summary>
    ///     The most Block that is known to be too little.
    /// </summary>
    private int tooLittle;

    /// <summary>
    ///     The Block to try next, or 0 once there is nothing left to try.
    /// </summary>
    public int Next { get; private set; } = guess;

    /// <summary>
    ///     The least Block that saves the creature, with the HP it then ends on. It is
    ///     <see langword="null"/> while the search is going, and when no Block saves the creature.
    /// </summary>
    public (int Block, int Hp)? Found => Next == 0 ? enough : null;

    /// <summary>
    ///     Takes the least HP that the creature can end on with <see cref="Next"/> more Block.
    /// </summary>
    public void Tell(int hp)
    {
        if (hp > 0)
            enough = (Next, hp);
        else
            tooLittle = Next;

        Next = enough is var (most, _) ? Between(most) : tooLittle < ENDLESS ? ENDLESS : 0;
    }

    /// <summary>
    ///     Returns the Block to try below <paramref name="most"/>, which is enough, or 0 when nothing is
    ///     left to try. It tries one below a right guess first. Past a guess that is too low, it takes
    ///     steps of 1, 2, 4, and so on, because the guess is usually close.
    /// </summary>
    private int Between(int most)
    {
        if (most - tooLittle <= 1)
            return 0;

        if (tooLittle == 0 && most == first)
            return most - 1;

        int step = Math.Max(1, 2 * (tooLittle - first));
        return Math.Min((most + tooLittle) / 2, first + step);
    }
}

using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Odds;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     The search for the least Block that saves a creature.
/// </summary>
public class LeastBlockTests
{
    /// <summary>
    ///     The second trial is one Block lower, and proves that the guess is the least.
    /// </summary>
    [Theory]
    [InlineData(6, 6, 2)]
    [InlineData(1, 1, 1)]
    public void ARightGuessTakesTwoTrials(int guess, int least, int trials)
    {
        Search(guess, least).ShouldBe(((least, 1), trials));
    }

    /// <summary>
    ///     A relic that softens each hit makes the guess too high, and one that acts only without Block
    ///     makes it too low.
    /// </summary>
    [Fact]
    public void AWrongGuessStillEndsOnTheLeast()
    {
        foreach (int guess in Enumerable.Range(1, 60))
        {
            foreach (int least in Enumerable.Range(1, 60))
            {
                ((int Block, int Hp)? found, int trials) = Search(guess, least);

                found.ShouldBe((least, 1));
                trials.ShouldBeLessThan(15);
            }
        }
    }

    /// <summary>
    ///     With a guess of 9, 10 and 11 save the creature, 12 to 15 don't, and 16 do again.
    /// </summary>
    [Fact]
    public void AGapInWhatSavesDoesNotHideTheLeast()
    {
        LeastBlock search = new(9);
        while (search.Next > 0)
            search.Tell(search.Next is 10 or 11 or > 15 ? 1 : 0);

        search.Found.ShouldBe((10, 1));
    }

    [Fact]
    public void WhatKillsThroughEndlessBlockHasNoAnswer()
    {
        Search(11, int.MaxValue).ShouldBe((null, 2));
    }

    /// <summary>
    ///     The HP is what the creature ends on with exactly the Block found.
    /// </summary>
    [Fact]
    public void TheHpIsThatOfTheLeastBlock()
    {
        LeastBlock search = new(4);
        search.Found.ShouldBeNull();

        search.Tell(9);
        search.Found.ShouldBeNull();
        search.Tell(5);
        search.Next.ShouldBe(1);
        search.Tell(0);
        search.Next.ShouldBe(2);
        search.Tell(3);

        search.Found.ShouldBe((2, 3));
    }

    /// <summary>
    ///     Searches from <paramref name="guess"/> for a creature that lives on 1 HP with
    ///     <paramref name="least"/> more Block. Each Block past it is another HP.
    /// </summary>
    private static ((int Block, int Hp)? Found, int Trials) Search(int guess, int least)
    {
        LeastBlock search = new(guess);
        int trials = 0;

        for (; search.Next > 0 && trials < 100; trials++)
            search.Tell(search.Next >= least ? (search.Next - least) + 1 : 0);

        return (search.Found, trials);
    }
}

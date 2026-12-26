using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What the hits of a card on random enemies come to, and which outcomes of them are likely.
/// </summary>
public class RandomHitsTests
{
    [Fact]
    public void HitsAreWrittenWithTheirTotal()
    {
        Of(3, new CardDamage(CardTarget.RandomEnemy, 5m, 5)).ShouldBe("5x5 (25)");
        // A card that attacks once in a loop says the same as one with several hits.
        Of(3, Single(5m), Single(5m)).ShouldBe("5x2 (10)");
        Of(3, new CardDamage(CardTarget.RandomEnemy, 5m, 2), Single(8m)).ShouldBe("5x2 + 8x1 (18)");
    }

    [Fact]
    public void ASingleHitOrASingleEnemyHasNoTotal()
    {
        Of(3, Single(5m)).ShouldBeNull();
        Of(1, new CardDamage(CardTarget.RandomEnemy, 5m, 5)).ShouldBeNull();
    }

    [Fact]
    public void OnlyTheCardsOwnRandomHitsCount()
    {
        CardDamage aimed = new(new CreatureId(2), 5m, 5);
        CardDamage answer = new(CardTarget.RandomEnemy, 6m, 5) { FromCard = false };

        RandomHits.Of([aimed, answer], 3, _ => 5).ShouldBeNull();
        RandomHits.Of(null, 3, _ => 5).ShouldBeNull();
    }

    [Theory]
    // With 5 hits of 5 among three enemies, it is 10 or 5 two times out of three.
    [InlineData(new[] { 0.329, 0.329, 0.165, 0.132, 0.041, 0.004 }, 2)]
    // One hit among three misses more often than not, and that it may land should be told.
    [InlineData(new[] { 0.67, 0.33 }, 2)]
    [InlineData(new[] { 0.2, 0.2, 0.2, 0.2, 0.2 }, 3)]
    [InlineData(new[] { 1.0 }, 1)]
    public void LikelyIsHalfOfTheTimeAndTwoWaysAtLeast(double[] chances, int likely)
    {
        CreatureForecast forecast = new(chances.Select((c, i) => new HpOutcome(20 - i, c, [])).ToList());

        forecast.Likely.Count.ShouldBe(likely);
    }

    private static CardDamage Single(decimal damage)
    {
        return new CardDamage(CardTarget.RandomEnemy, damage);
    }

    private static string? Of(int enemies, params CardStep[] steps)
    {
        return RandomHits.Of(steps, enemies, d => (int)d.Amount)?.Text;
    }
}

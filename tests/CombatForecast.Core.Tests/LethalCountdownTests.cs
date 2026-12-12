using CombatForecast.Core.Lethal;
using Xunit;

namespace CombatForecast.Core.Tests
{
    public class LethalCountdownTests
    {
        [Theory]
        [InlineData(16, 6, 4)]
        [InlineData(6, 6, 1)]
        [InlineData(7, 6, 2)]
        public void PoisonCountsTicksUntilDeath(int hp, int poison, int turns) =>
            Assert.Equal(turns, LethalCountdown.PoisonTurns(hp, poison));

        [Fact]
        public void PoisonThatRunsOutFirstIsNeverLethal() =>
            Assert.Null(LethalCountdown.PoisonTurns(30, 3));

        [Fact]
        public void PoisonThatTicksTwiceATurnKillsSooner() =>
            Assert.Equal(2, LethalCountdown.PoisonTurns(16, 6, ticksPerTurn: 2));

        [Theory]
        [InlineData(20, 20, true)]
        [InlineData(21, 20, false)]
        [InlineData(5, 0, false)]
        public void DoomKillsAtOrBelowItsAmount(int hp, int doom, bool kills) =>
            Assert.Equal(kills, LethalCountdown.DoomKills(hp, doom));
    }
}

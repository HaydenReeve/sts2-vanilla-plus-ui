namespace CombatForecast.Core.Lethal
{
    /// <summary>
    /// Estimates how many turns damage over time takes to kill a creature, assuming nothing else changes.
    /// </summary>
    public static class LethalCountdown
    {
        /// <summary>
        /// Returns the number of turns until Poison kills the creature, counting the next turn as one,
        /// or <see langword="null"/> when Poison runs out first. Each tick deals the current amount, then lowers it by one.
        /// </summary>
        /// <param name="hp">The creature's HP.</param>
        /// <param name="poison">The Poison amount.</param>
        /// <param name="ticksPerTurn">How many times Poison triggers each turn.</param>
        public static int? PoisonTurns(int hp, int poison, int ticksPerTurn = 1)
        {
            if (ticksPerTurn < 1)
            {
                return null;
            }

            for (int turn = 1; poison > 0; turn++)
            {
                for (int tick = 0; tick < ticksPerTurn && poison > 0; tick++)
                {
                    hp -= poison;
                    poison--;
                    if (hp <= 0)
                    {
                        return turn;
                    }
                }
            }

            return null;
        }

        /// <summary>Returns whether Doom kills the creature when it next triggers.</summary>
        /// <param name="hp">The creature's HP when Doom triggers.</param>
        /// <param name="doom">The Doom amount.</param>
        public static bool DoomKills(int hp, int doom) => doom > 0 && hp <= doom;
    }
}

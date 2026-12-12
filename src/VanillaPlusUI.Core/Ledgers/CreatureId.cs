namespace CombatForecast.Core.Ledgers
{
    /// <summary>
    /// Identifies one creature in a forecast. The game adapter assigns the value.
    /// </summary>
    /// <param name="Value">The adapter's identifier for the creature.</param>
    public readonly record struct CreatureId(int Value);
}

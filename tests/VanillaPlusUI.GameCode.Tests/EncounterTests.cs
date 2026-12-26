using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays a round of each of the game's own encounters, on each of its first turns, so every
///     monster takes the moves it opens with.
/// </summary>
public class EncounterTests
{
    private const int TURNS = 7;

    private readonly ITestOutputHelper output;

    /// <summary>
    ///     The encounters a run can hold. The others are leftovers of older versions, or need a room that
    ///     isn't there.
    /// </summary>
    internal static IReadOnlyList<Type> Encounters { get; } = Models
        .All<EncounterModel>()
        .Where(e => !e.Name.StartsWith("Deprecated", StringComparison.Ordinal)
            && !e.Name.Contains("Architect", StringComparison.Ordinal)
            && !e.Name.Contains("FakeMerchant", StringComparison.Ordinal)
        )
        .ToList();

    public EncounterTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    /// <summary>
    ///     Mercury Hourglass hits every enemy after it has acted, and Poison hits it before.
    /// </summary>
    [GameTheory]
    [InlineData(1, 0, 0)]
    [InlineData(1, 5, 0)]
    [InlineData(1, 5, 4)]
    [InlineData(2, 0, 0)]
    [InlineData(2, 5, 4)]
    public void EveryMove(int players, int poison, int hp)
    {
        IEnumerable<(string, Type, int)> rounds = Encounters.SelectMany(e =>
            Enumerable.Range(0, TURNS).Select(t => (e.Name, e, t))
        );
        Sweep.Check(output, 570, rounds, Play);

        return;

        Comparison? Play((string, Type Encounter, int Turns) round)
        {
            using Fight fight = new(round.Encounter, players);

            for (int i = 0; i < round.Turns; i++)
            {
                Heal();
                fight.EndTurn();
                if (fight.IsOver)
                    return null;
            }

            Heal();
            fight.GiveRelic(typeof(MercuryHourglass));

            foreach (Creature enemy in poison == 0 ? [] : fight.Enemies.ToList())
                fight.Give<PoisonPower>(enemy, poison);

            if (hp > 0
                && fight.Enemies.FirstOrDefault(e => e.IsAlive) is
                    { } first)
                Fight.SetHp(first, hp, first.MaxHp);

            return fight.Play();

            void Heal()
            {
                foreach (Creature player in fight.Others.Prepend(fight.You))
                    Fight.SetHp(player, 80, 80);
            }
        }
    }
}

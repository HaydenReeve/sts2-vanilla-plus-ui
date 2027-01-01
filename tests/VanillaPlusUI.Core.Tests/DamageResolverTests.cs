using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class DamageResolverTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId osty = new(2);

    /// <summary>
    ///     The game counts a hit as blocked when it meets block and costs no HP. One for nothing without
    ///     block isn't blocked, and neither is one that Osty takes the rest of.
    /// </summary>
    [Theory]
    [InlineData(5, 10, false, false, true)]
    [InlineData(10, 10, false, false, true)]
    [InlineData(11, 10, false, false, false)]
    [InlineData(0, 10, false, false, true)]
    [InlineData(0, 0, false, false, false)]
    [InlineData(5, 10, true, false, false)]
    [InlineData(5, 0, false, true, false)]
    [InlineData(11, 10, false, true, false)]
    [InlineData(5, 10, false, true, true)]
    public void AHitIsBlockedAsTheGameHasIt(int damage, int block, bool isUnblockable, bool isGuarded, bool isBlocked)
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 40, 70, block),
                new CreatureState(osty, Side.Player, 20, 20, 0, you).WithPowerDelta(
                    FakeStages.GUARD,
                    isGuarded ? 1 : 0
                ),
            ]
        );
        List<LedgerEvent> events = [];

        new DamageResolver(new FakeStages()).Resolve(
            start,
            new DamageRequest(you, damage, null, isUnblockable ? DamageFlags.Unblockable : DamageFlags.None),
            events
        );

        events.OfType<HitLanded>().ShouldHaveSingleItem().WasBlocked.ShouldBe(isBlocked);
    }

    /// <summary>
    ///     The first pet has 3 HP and the second has 6.
    /// </summary>
    [Theory]
    [InlineData(false, 13, 6)]
    [InlineData(true, 19, 0)]
    public void WhatIsLeftOfAHitGoesToTheNextPetBesideAModThatPassesItOn(bool passesOn, int left, int second)
    {
        CreatureId pet = new(3);
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 20, 70, 0),
                new CreatureState(osty, Side.Player, 3, 3, 0, you).WithPowerDelta(FakeStages.GUARD, 1),
                new CreatureState(pet, Side.Player, 6, 6, 0, you).WithPowerDelta(FakeStages.GUARD, 1),
            ]
        );
        DamageResolver resolver = new(new FakeStages()) { PassesOn = _ => passesOn };

        Ledger end = resolver.Resolve(start, new DamageRequest(you, 10), []);

        new[] { you, osty, pet }.Select(c => end[c].Hp).ShouldBe([left, 0, second]);
    }
}

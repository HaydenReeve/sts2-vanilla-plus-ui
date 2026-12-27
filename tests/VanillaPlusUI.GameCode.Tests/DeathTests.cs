using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Rounds where something answers a death or stops it.
/// </summary>
public class DeathTests
{
    /// <summary>
    ///     A segment that lies dead until the others bring it back can hold block, which the game clears.
    ///     The block of the dead changes nothing, so the forecast has nothing to say of it.
    /// </summary>
    [GameFact]
    public void TheBlockOfADeadSegmentIsLeftOut()
    {
        using Fight fight = new(typeof(DecimillipedeElite));
        Creature segment = fight.Enemies[0];
        Fight.SetHp(segment, 1, 40);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), segment);
        segment.GainBlockInternal(2);

        Assert.Equal((0, 2), (segment.CurrentHp, segment.Block));
        Assert.Empty(fight.Play().Differences);
    }

    /// <summary>
    ///     The Gambit is gone once it has killed you, so the second hit doesn't kill you again.
    /// </summary>
    [GameFact]
    public void TheGambitKillsYouOnce()
    {
        using Fight fight = new(2, 6);
        fight.Give<TheGambitPower>(fight.You, 1).GivePotion(typeof(FairyInABottle));

        Comparison comparison = fight.Play();

        Assert.Empty(comparison.Differences);
        Assert.Equal(18, fight.You.CurrentHp);
    }

    /// <summary>
    ///     The Waterfall Giant's first move gives it the power that turns its death into its last form,
    ///     whose HP the forecast leaves out.
    /// </summary>
    [GameFact]
    public void APowerGainedInTheRoundAnswersADeath()
    {
        using Fight fight = new(typeof(WaterfallGiantBoss));
        fight.Give<DoomPower>(fight.Enemies[0], 999);

        Assert.Contains("POWER.STEAM_ERUPTION_POWER", fight.Play().Unread);
    }

    /// <summary>
    ///     Beating Remnant caps what you lose in a turn at 20 HP, and the game doesn't count the hit that
    ///     kills. So after the Fairy brings you back with 24, the next hit still costs its 15.
    /// </summary>
    [GameFact]
    public void ALossCapForgetsTheHitThatKills()
    {
        using Fight fight = new(2, 15);
        Fight.SetHp(fight.You, 10, 80);
        fight.GiveRelic(typeof(BeatingRemnant)).GivePotion(typeof(FairyInABottle));

        fight.AssertRight(24 - 15);
    }

    [GameFact]
    public void YourDoomWaitsNoLongerOnceTheFightIsWon()
    {
        using Fight fight = new();
        Fight.SetHp(fight.You, 20, 80);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.AddOrb(typeof(GlassOrb), 1).Give<DoomPower>(fight.You, 25);

        fight.AssertRight(20);
        Assert.True(fight.IsOver);
    }

    /// <summary>
    ///     Lizard Tail brings you back with half your HP, and Fairy in a Bottle with 30%, rounded down.
    /// </summary>
    [GameTheory]
    [InlineData(true, false, 80, 40)]
    [InlineData(false, true, 80, 24)]
    [InlineData(true, false, 75, 37)]
    [InlineData(false, true, 75, 22)]
    [InlineData(true, true, 80, 24)]
    public void SomethingBringsYouBack(bool tail, bool fairy, int maxHp, int hp)
    {
        using Fight fight = new(damage: 15);
        Fight.SetHp(fight.You, 10, maxHp);
        if (tail)
            fight.GiveRelic(typeof(LizardTail));

        if (fairy)
            fight.GivePotion(typeof(FairyInABottle));

        fight.AssertRight(hp);
    }

    /// <summary>
    ///     Each enemy attacks for 45, so each brings you back from one of them.
    /// </summary>
    [GameTheory]
    [InlineData(1, 1, true, 24)]
    [InlineData(2, 1, true, 40)]
    [InlineData(2, 2, false, 24)]
    [InlineData(3, 2, true, 40)]
    [InlineData(2, 1, false, 0)]
    [InlineData(3, 1, true, 0)]
    public void EachBringsYouBackOnce(int enemies, int fairies, bool tail, int hp)
    {
        using Fight fight = new(enemies, 45);
        Fight.SetHp(fight.You, 10, 80);
        for (int i = 0; i < fairies; i++)
            fight.GivePotion(typeof(FairyInABottle));

        if (tail)
            fight.GiveRelic(typeof(LizardTail));

        fight.AssertRight(hp);
    }

    [GameFact]
    public void ACardThatKillsIsPreviewedWithALizardTail()
    {
        using Fight fight = new(2);
        fight.GiveRelic(typeof(LizardTail));
        Fight.SetHp(fight.Enemies[0], 3, 40);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, typeof(StrikeIronclad)))!;

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     The Parafright dies to Poison before it acts, and comes back in place of its attack.
    /// </summary>
    [GameFact]
    public void AnIllusionThatDiesComesBackInItsOwnTurn()
    {
        using Fight fight = new(typeof(TheObscuraNormal));
        fight.EndTurn();
        Creature illusion = fight.Enemies.Single(e => e.HasPower<IllusionPower>());
        Fight.SetHp(illusion, 3, illusion.MaxHp);
        fight.Give<PoisonPower>(illusion, 5);

        // The Obscura beside it still attacks.
        fight.AssertRight(70);
        Assert.Equal(illusion.MaxHp, illusion.CurrentHp);
    }

    [GameFact]
    public void NothingBringsYouBackFromTheSandpit()
    {
        using Fight fight = new(typeof(TheInsatiableBoss));
        fight.GiveRelic(typeof(LizardTail));

        while (fight.Enemies[0].GetPowerAmount<SandpitPower>() != 1)
        {
            Fight.SetHp(fight.You, 80, 80);
            fight.EndTurn();
        }

        Fight.SetHp(fight.You, 80, 80);
        fight.AssertRight(0);
    }

    /// <summary>
    ///     The first enemy dies to Poison before it acts, and Explosive hits you as it does.
    /// </summary>
    [GameFact]
    public void AnExplosiveEnemyHurtsYouAsItDies()
    {
        using Fight fight = new(2);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give<PoisonPower>(fight.Enemies[0], 5).Give<ExplosivePower>(fight.Enemies[0], 6);

        fight.AssertRight(64);
    }
}

using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Display;

using Xunit;

using static VanillaPlusUI.GameCode.Tests.LineTests;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     What a line lists before its equals sign: the causes, and how they add up.
/// </summary>
public class SumTests
{
    private const string INTANGIBLE = "POWER.INTANGIBLE_POWER";
    private const string PLATING = "POWER.PLATING_POWER";
    private const string POISON = "POWER.POISON_POWER";
    private const string STRENGTH = "POWER.STRENGTH_POWER";
    private const string VULNERABLE = "POWER.VULNERABLE_POWER";
    private const string WEAK = "POWER.WEAK_POWER";
    private const string DEFEND = "CARD.DEFEND_IRONCLAD";
    private const string BURN = "CARD.BURN";

    /// <summary>
    ///     14 block, 4 Plating, an attack of 8x2 on a Vulnerable player, and 3 Poison after the block
    ///     clears. A hovered card's block joins the block on the shield, and isn't a cause.
    /// </summary>
    [Fact]
    public void EveryCauseIsATermAndTheyAddUp()
    {
        ReceiptLine[] lines =
        [
            Gain(PLATING, 4), Hit(HpLoss.ATTACK, 8, 18, 6, 2, new Modifier(VULNERABLE, 4)), Cleared(0),
            Hit(POISON, 3, 0, 3),
        ];

        WithBlock(14, lines).ShouldBe("14 +4 Plating -16 ATTACK -8 Vulnerable -3 Poison");
        WithBlock(9, [Gain(DEFEND, 5), .. lines], DEFEND).ShouldBe("14 +4 Plating -16 ATTACK -8 Vulnerable -3 Poison");
    }

    /// <summary>
    ///     In a line that has the block left, the causes stay when block stops every hit, and when more
    ///     comes after the last one. HP that comes back and a summon that takes the rest of an attack
    ///     don't change that. What clears as the next turn starts isn't one.
    /// </summary>
    [Fact]
    public void TheCausesStayWhenTheRoundCostsNoHp()
    {
        ReceiptLine burn = Hit(BURN, 2, 6, 0, 3);

        WithBlock(8, []).ShouldBe("8 ");
        WithBlock(8, [Gain(PLATING, 4), Cleared(12)]).ShouldBe("8 +4 Plating");
        WithBlock(8, [burn, Gain(PLATING, 4), Cleared(6)]).ShouldBe("8 +4 Plating -6 Burn");
        WithBlock(8, [burn, Healed(8), Cleared(2)]).ShouldBe("8 -6 Burn +8 Regen");
        WithBlock(8, [burn with { Chance = 0.5 }]).ShouldBe("8 -6? Burn");
        WithBlock(8, [Hit(HpLoss.ATTACK, 14, 8, 0)]).ShouldBe("8 -8 ATTACK");
    }

    /// <summary>
    ///     Another mod's effect takes block before the hits come. It has no name, and the sum still adds
    ///     up.
    /// </summary>
    [Fact]
    public void BlockThatAnEffectTakesIsATerm()
    {
        ReceiptLine taken = Cleared(5) with { Moment = ReceiptMoment.EnemyTurnStart };

        WithBlock(20, [taken, Hit(HpLoss.ATTACK, 10, 10, 0)]).ShouldBe("20 -10 ATTACK -5 ");
    }

    /// <summary>
    ///     A line without the block left lists only what cost HP. Poison goes past block. A Burn that used
    ///     up block let more of the attack through.
    /// </summary>
    [Fact]
    public void ALineWithoutTheBlockLeftListsOnlyWhatCostsHp()
    {
        ReceiptLine stopped = Hit(HpLoss.ATTACK, 12, 24, 0, 2);

        HpAlone(30, [Gain(PLATING, 4), stopped, Cleared(10), Hit(POISON, 3, 0, 3)]).ShouldBe("-3 Poison");
        HpAlone(14, [Hit(BURN, 2, 2, 0), Hit(HpLoss.ATTACK, 20, 12, 8)]).ShouldBe("14 -20 ATTACK -2 Burn");
        HpAlone(0, [Healed(8), Hit(POISON, 3, 0, 3)]).ShouldBe("+8 Regen -3 Poison");
    }

    /// <summary>
    ///     Weak has a term of its own, and the enemy's Strength is part of its attack. When something took
    ///     a part of the hit after block, the damage and its modifier would say too much.
    /// </summary>
    [Fact]
    public void OnlyDebuffsStandApartFromTheirAttack()
    {
        WithBlock(5, [Hit(HpLoss.ATTACK, 12, 5, 7, 1, new Modifier(STRENGTH, 4), new Modifier(WEAK, -4))])
            .ShouldBe("5 -16 ATTACK +4 Weak");
        WithBlock(5, [Hit(HpLoss.ATTACK, 16, 5, 10, 1, new Modifier(VULNERABLE, 8))]).ShouldBe("5 -15 ATTACK");
    }

    /// <summary>
    ///     An attack that may not land stays apart from the one that is sure to.
    /// </summary>
    [Fact]
    public void AnAttackInDoubtIsATermOfItsOwn()
    {
        ReceiptLine[] lines = [Hit(HpLoss.ATTACK, 11, 0, 11), Hit(HpLoss.ATTACK, 16, 0, 16) with { Chance = 0.64 }];

        WithBlock(0, lines).ShouldBe("0 -11 ATTACK -16? ATTACK");
    }

    /// <summary>
    ///     An enemy's block stops an attack, and then a card takes the block away. The attack is the same,
    ///     although only the second line lists it.
    /// </summary>
    [Fact]
    public void ACauseThatBlockStoppedIsComparedByAllThatItDoes()
    {
        Sum stopped = Of(8, false, [Hit(HpLoss.ATTACK, 8, 8, 0)]);
        Sum hurt = Of(0, false, [Hit(HpLoss.ATTACK, 8, 0, 8)]);

        stopped.Terms.ShouldBeEmpty();
        hurt.GainOver(stopped, hurt.Terms.Single()).ShouldBe(0);
    }

    /// <summary>
    ///     A cause that the line has both times is compared as the line shows it, so a card that gives
    ///     Buffer makes the attacks better. One attack that is sure and one in doubt are the same cause.
    /// </summary>
    [Fact]
    public void ACardThatChangesACauseSaysHowMuch()
    {
        Sum attacked = Of(0, true, [Hit(HpLoss.ATTACK, 10, 0, 20, 2)]);
        Sum buffered = Of(0, true, [Hit(HpLoss.ATTACK, 10, 0, 10, 2)]);
        Sum vulnerable = Of(30, true, [Hit(HpLoss.ATTACK, 10, 30, 0, 2, new Modifier(VULNERABLE, 5))]);
        Sum inDoubt = Of(0, true, [Hit(HpLoss.ATTACK, 11, 0, 11), Hit(HpLoss.ATTACK, 16, 0, 16) with { Chance = 0.5 }]);

        buffered.GainOver(attacked, buffered.Terms.Single()).ShouldBe(10);
        vulnerable.Terms.Select(t => vulnerable.GainOver(Sum.Nothing, t)).ShouldBe([-20, -10]);
        inDoubt.Terms.Select(t => inDoubt.GainOver(inDoubt, t)).ShouldBe([0, 0]);
    }

    /// <summary>
    ///     More block meets more of an attack whose rest a summon takes, and an attack that may not come
    ///     is a term of its own. Neither makes the attack worse.
    /// </summary>
    [Fact]
    public void AnAttackThatOnlyLooksWorseIsNot()
    {
        Sum before = Of(5, true, [Hit(HpLoss.ATTACK, 12, 5, 0)]);
        Sum defended = Of(5, true, [Gain(DEFEND, 5), Hit(HpLoss.ATTACK, 12, 10, 0)], DEFEND);
        ReceiptLine hit = Hit(HpLoss.ATTACK, 10, 0, 15, 1, new Modifier(VULNERABLE, 5));
        Sum inDoubt = Of(0, true, [hit with { Chance = 0.5 }]);

        defended.GainOver(before, defended.Terms.Single()).ShouldBe(0);
        inDoubt.GainOver(Of(0, true, [hit]), inDoubt.Terms.Single()).ShouldBe(0);
    }

    /// <summary>
    ///     Without room, one term each stands for all block, all damage, and all healing. Vulnerable and
    ///     Weak are a part of the damage. A kind with one cause keeps that cause, and a total of several
    ///     is in doubt when one of them is.
    /// </summary>
    [Fact]
    public void ALineHasAtMostThreeTotals()
    {
        ReceiptLine weak = Hit(HpLoss.ATTACK, 12, 0, 8, 1, new Modifier(WEAK, -4));
        ReceiptLine burn = Hit(BURN, 2, 0, 2);
        Sum sum = Of(0, true, [Gain(PLATING, 4), burn, Healed(3), weak, Gain(PLATING, 4)]);
        Sum doubt = Of(0, true, [Gain(PLATING, 4), Gain(DEFEND, 5), burn, burn with { Source = POISON, Chance = 0.5 }]);

        Written(sum).ShouldBe("+8 Plating; -10 total; +3 Regen");
        Written(doubt).ShouldBe("+9 total; -4? total");
        Written(Sum.Nothing).ShouldBe("");

        static string Written(Sum sum)
        {
            return string.Join(
                "; ",
                Sum
                    .TotalsOf(sum.Terms)
                    .Select(t => $"{t.Amount:+0;-0}{(t.InDoubt ? "?" : "")} {(t.IsTotal ? "total" : Name(t.Source))}")
            );
        }
    }

    /// <summary>
    ///     The total changes as far as its causes do. One that the card takes away counts, and one that
    ///     only leaves the line because block stops it in full doesn't.
    /// </summary>
    [Fact]
    public void ATotalChangesWithItsCauses()
    {
        ReceiptLine attack = Hit(HpLoss.ATTACK, 7, 0, 7);
        ReceiptLine poison = Hit(POISON, 3, 0, 3);
        Sum before = Of(0, false, [attack, poison]);
        Sum killed = Of(0, false, [poison]);
        Sum stopped = Of(7, false, [attack with { BlockChange = -7, HpChange = 0 }, poison]);

        killed.GainOver(before, TermKind.Damage).ShouldBe(7);
        stopped.GainOver(before, TermKind.Damage).ShouldBe(0);
        before.GainOver(killed, TermKind.Damage).ShouldBe(-7);
        before.GainOver(killed, TermKind.Healing).ShouldBe(0);
    }

    /// <summary>
    ///     A summon takes 3 of an attack of 15 that Vulnerable raised, so the line has the rest in one
    ///     piece. The card's block stops both pieces, and the attack is the same. A summon that takes 5
    ///     makes it better.
    /// </summary>
    [Fact]
    public void AnAttackInPiecesIsComparedAsAWhole()
    {
        ReceiptLine attack = Hit(HpLoss.ATTACK, 10, 10, 2, 1, new Modifier(VULNERABLE, 5));
        Sum rest = Of(10, true, [attack]);
        Sum pieces = Of(15, true, [attack with { BlockChange = -15, HpChange = 0 }]);
        Sum hurt = Of(0, true, [attack with { BlockChange = 0, HpChange = -15 }]);
        Sum helped = Of(0, true, [attack with { BlockChange = 0, HpChange = -10 }]);

        (rest.Terms.Count, pieces.Terms.Count, helped.Terms.Count).ShouldBe((1, 2, 1));
        pieces.Terms.Select(t => pieces.GainOver(rest, t)).ShouldBe([0, 0]);
        helped.GainOver(hurt, helped.Terms.Single()).ShouldBe(5);
    }

    /// <summary>
    ///     Intangible leaves 1 of an attack of 10, less than Vulnerable adds to it. The attack keeps its
    ///     minus.
    /// </summary>
    [Fact]
    public void AnAttackNeverHasAPlus()
    {
        HpAlone(0, [Hit(HpLoss.ATTACK, 10, 0, 1, 1, new Modifier(VULNERABLE, 5), new Modifier(INTANGIBLE, -14))])
            .ShouldBe("-1 ATTACK");
    }

    /// <summary>
    ///     Writes a line that has the block left, up to the equals sign. What is there has to add up to
    ///     what comes after it: the block left and the change in HP.
    /// </summary>
    private static string WithBlock(int block, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        Sum sum = Of(block, true, lines, card);
        RoundEnd end = EndOf(block, lines, card);
        (end.Block + sum.Terms.Sum(t => t.Amount)).ShouldBe(end.BlockLeft!.Value - end.Loss);
        return $"{end.Block} {Terms(sum)}";
    }

    /// <summary>
    ///     Writes a line that has the HP alone, up to the equals sign, with the block when that is used
    ///     up.
    /// </summary>
    private static string HpAlone(int block, IReadOnlyList<ReceiptLine> lines)
    {
        Sum sum = Of(block, false, lines);
        int net = sum.Terms.Sum(t => t.Amount);
        int change = lines.Sum(l => l.HpChange);
        change.ShouldBeOneOf(net, block + net);
        return net == change ? Terms(sum) : $"{block} {Terms(sum)}";
    }

    private static Sum Of(int block, bool endsInBlock, IReadOnlyList<ReceiptLine> lines, string? card = null)
    {
        return Sum.Of(new Receipt(80, block, lines), card, endsInBlock, s => s is VULNERABLE or WEAK);
    }

    private static string Terms(Sum sum)
    {
        return string.Join(" ", sum.Terms.Select(t => $"{t.Amount:+0;-0}{(t.InDoubt ? "?" : "")} {Name(t.Source)}"));
    }

    private static string? Name(string? source)
    {
        if (source is null or HpLoss.ATTACK)
            return source;

        string name = source.Split('.')[^1].Split('_')[0];
        return $"{name[0]}{name[1..].ToLowerInvariant()}";
    }

    private static ReceiptLine Healed(int hp)
    {
        return new ReceiptLine(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.Healed, "POWER.REGEN_POWER", hp)
        {
            HpChange = hp,
        };
    }
}

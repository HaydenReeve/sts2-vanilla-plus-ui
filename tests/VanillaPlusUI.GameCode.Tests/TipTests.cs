using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Display;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     What the tooltip of a creature says, and how its effects go into rows.
/// </summary>
public class TipTests
{
    private const string BUFFER = "POWER.BUFFER_POWER";
    private const string DEFEND = "CARD.DEFEND_IRONCLAD";
    private const string DOOM = "POWER.DOOM_POWER";
    private const string PLATING = "POWER.PLATING_POWER";
    private const string POISON = "POWER.POISON_POWER";
    private const string STRENGTH = "POWER.STRENGTH_POWER";
    private const string VULNERABLE = "POWER.VULNERABLE_POWER";

    private static readonly ReceiptLine plating
        = new(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.BlockGained, PLATING, 4)
        {
            BlockChange = 4, HpAfter = 80, BlockAfter = 18,
        };

    /// <summary>
    ///     Each moment has its effects in order, and then the block and the HP after it.
    /// </summary>
    [Fact]
    public void ARoundIsToldInOrderWithWhatIsLeftAfterEachMoment()
    {
        string[] told = Told(
            80,
            plating,
            Attack(8, 2, new Modifier(VULNERABLE, 4)) with { HpChange = -6, BlockChange = -18, HpAfter = 74 },
            Poison(3) with { HpAfter = 71 }
        );

        Assert.Equal(
            [
                "80 > 71", "Your turn ends: Plating +4 | 18 block, 80 HP",
                "Enemies act: ATTACK 8x2 Vulnerable +4x2 | 74 HP", "Your turn starts: Poison \u22123 | 71 HP",
            ],
            told
        );
    }

    /// <summary>
    ///     Block that drops off is told before the Poison that follows it, with the HP between.
    /// </summary>
    [Fact]
    public void BlockThatClearsHasARowOfItsOwn()
    {
        ReceiptLine cleared = new(ReceiptMoment.PlayerTurnStart, ReceiptEvent.BlockCleared, null, 0)
        {
            BlockChange = -6, HpAfter = 80,
        };
        string[] told = Told(80, cleared, Poison(3) with { HpAfter = 77 });

        Assert.Equal(["80 > 77", "Your turn starts: (cleared) \u22126 | 80 HP", ": Poison \u22123 | 77 HP"], told);
    }

    /// <summary>
    ///     Past 0 HP, each moment says how much more HP the creature needed.
    /// </summary>
    [Fact]
    public void ADeathShowsWhatWasMissing()
    {
        string[] told = Told(
            80,
            Attack(64, 1, new Modifier(VULNERABLE, 32)) with { HpChange = -80, Overkill = 1 },
            Poison(3) with { HpChange = 0, Overkill = 3 }
        );

        Assert.Equal(
            [
                "80 > 0", "Enemies act: ATTACK 64 Vulnerable +32 | dead, 1 short",
                "Your turn starts: Poison \u22123 | dead, 4 short",
            ],
            told
        );
    }

    /// <summary>
    ///     A hit that may not land is named by its chance, and the heading has every other HP.
    /// </summary>
    [Fact]
    public void SomethingInDoubtGoesUnderItsOdds()
    {
        CreatureForecast forecast = new(
            [new HpOutcome(0, 0.64, []), new HpOutcome(9, 0.2, []), new HpOutcome(12, 0.16, [])]
        );
        ReceiptLine[] lines =
        [
            Attack(11, 1) with { HpAfter = 9 },
            Attack(14, 1, new Modifier(STRENGTH, 2)) with { HpChange = -9, Overkill = 7, Chance = 0.64 },
        ];
        TipText tip = TipText.Of(forecast, new Receipt(20, 0, lines, []), 20, null)!;

        Assert.Equal(("64%", (9, 12)), (tip.Odds, tip.Others));
        Assert.Equal(
            ["Enemies act: ATTACK 11 | 9 HP", "64% chance: ATTACK 14 Strength +2 | dead, 7 short"],
            tip.Moments.Select(Text)
        );
    }

    /// <summary>
    ///     What a hovered card does comes first, under the name of the card.
    /// </summary>
    [Fact]
    public void ACardsOwnEffectsGoUnderItsName()
    {
        string[] told = Told(
            80,
            [plating with { Source = DEFEND, Amount = 5, BlockAfter = 19 }, plating with { BlockAfter = 23 }],
            (DEFEND, "Defend")
        );

        Assert.Equal(
            ["80 > 80", "Defend: Defend +5 | 19 block, 80 HP", "Your turn ends: Plating +4 | 23 block, 80 HP"],
            told
        );
    }

    /// <summary>
    ///     Buffer takes 3 from the damage. Beside an attack that reads -3, and beside HP lost to Poison it
    ///     gives the 3 back.
    /// </summary>
    [Fact]
    public void WhatChangesALossHasTheLosssSign()
    {
        Modifier[] buffer = [new(BUFFER, -3)];
        string[] told = Told(
            80,
            Attack(3, 1) with { HpModifiers = buffer, HpAfter = 80 },
            Poison(3) with { HpChange = 0, HpModifiers = buffer, HpAfter = 80 }
        );

        Assert.Equal(
            [
                "80 > 80", "Enemies act: ATTACK 3 Buffer \u22123 | 80 HP",
                "Your turn starts: Poison \u22123 Buffer +3 | 80 HP",
            ],
            told
        );
    }

    /// <summary>
    ///     An effect that kills takes all the HP there is.
    /// </summary>
    [Fact]
    public void AKillTakesWhateverIsLeft()
    {
        ReceiptLine kill = new(ReceiptMoment.EnemyTurnEnd, ReceiptEvent.Killed, DOOM, 0) { HpChange = -17 };

        Assert.Equal(["17 > 0", "Enemies\u2019 turn ends: Doom \u221217 | dead"], Told(17, kill));
    }

    /// <summary>
    ///     No effect means no tooltip, unless there is something that the forecast leaves out.
    /// </summary>
    [Fact]
    public void ACreatureThatNothingHappensToHasNoTooltip()
    {
        CreatureForecast forecast = new([new HpOutcome(80, 1d, [])]);

        Assert.Null(TipText.Of(forecast, null, 80, null));
        // What the forecast can't work out is worth telling on its own.
        Assert.Equal([BUFFER], TipText.Of(forecast with { NotPreviewed = [BUFFER] }, null, 80, null)!.NotCounted);
    }

    /// <summary>
    ///     The rows break where an effect or the figures would not fit.
    /// </summary>
    [Theory]
    [InlineData(new[] { 50f, 50f }, 60f, new[] { 0 })]
    // The figures need the end of the last row, so the last effect goes down to them.
    [InlineData(new[] { 150f, 100f }, 60f, new[] { 0, 1 })]
    // An effect too wide to share a row with them leaves them one of their own.
    [InlineData(new[] { 280f }, 60f, new[] { 0, 1 })]
    [InlineData(new[] { 200f, 200f, 60f }, 60f, new[] { 0, 1, 2 })]
    [InlineData(new float[0], 60f, new[] { 0 })]
    public void EffectsFillRowsAndLeaveRoomForTheFigures(float[] widths, float right, int[] rows)
    {
        Assert.Equal(rows, ForecastTip.RowsOf(widths, right));
    }

    private static ReceiptLine Attack(int amount, int times, params Modifier[] modifiers)
    {
        return new ReceiptLine(ReceiptMoment.EnemyActions, ReceiptEvent.Hit, HpLoss.ATTACK, amount)
        {
            Times = times, Modifiers = modifiers,
        };
    }

    private static ReceiptLine Poison(int amount)
    {
        return new ReceiptLine(ReceiptMoment.PlayerTurnStart, ReceiptEvent.Hit, POISON, amount) { HpChange = -amount };
    }

    private static string[] Told(int hp, params ReceiptLine[] lines)
    {
        return Told(hp, lines, null);
    }

    private static string[] Told(int hp, ReceiptLine[] lines, (string Id, string Name)? card)
    {
        CreatureForecast forecast = new([new HpOutcome(lines[^1].HpAfter, 1d, [])]);
        TipText tip = TipText.Of(forecast, new Receipt(hp, 0, lines, []), hp, card)!;
        Assert.Null(tip.Odds);
        return [$"{tip.Hp} > {tip.Worst}", .. tip.Moments.Select(Text)];
    }

    private static string Text(TipMoment moment)
    {
        IEnumerable<string> effects = moment.Effects.SelectMany(e => e).Select(p => $"{Name(p.Cause)} {p.Figure}");
        string left = moment.Hp > 0 ? $"{moment.Hp} HP" : moment.Missing > 0 ? $"dead, {moment.Missing} short" : "dead";
        string block = moment.Block > 0 ? $"{moment.Block} block, " : "";
        return $"{moment.Name}: {string.Join(" ", effects)} | {block}{left}";
    }

    private static string Name(Term? cause)
    {
        string name = cause?.Source!.Split('.')[^1].Split('_')[0] ?? "(cleared)";
        return name is HpLoss.ATTACK or "(cleared)" ? name : $"{name[0]}{name[1..].ToLowerInvariant()}";
    }
}

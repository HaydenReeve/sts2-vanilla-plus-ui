using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Orbs;

using Shouldly;

using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Runs the frames in which the forecast of a hovered card is worked out and handed to the
///     display.
/// </summary>
public class FeedTests
{
    private static readonly TimeSpan longEnough = TimeSpan.FromSeconds(30);

    [GameTheory]
    [InlineData(typeof(StrikeIronclad), null)]
    [InlineData(typeof(TwinStrike), Refusal.Unreadable)]
    public void TheDisplayLearnsWhyACardHasNoPreview(Type type, Refusal? reason)
    {
        using Fight fight = new();
        Hover(fight.Add(PileType.Hand, type), fight.Enemies[0]);
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();

        // The first frame ends with the round as it stands, and the card's own forecast follows.
        Finish();

        Assert.NotNull(ForecastFeed.Last);
        Assert.Equal(reason, ForecastDisplay.Refused);
    }

    /// <summary>
    ///     The room can already be on screen, so no one frame takes it all.
    /// </summary>
    [GameFact]
    public void ARehearsalTakesManyFramesAndShowsNothingAfterwards()
    {
        using Fight fight = new();
        fight.Add(PileType.Draw, typeof(StrikeIronclad));
        Rehearsal rehearsal = new();
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();
        int frames = 1;

        for (; frames < 10_000 && rehearsal.GoOn(); frames++)
            SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();

        frames.ShouldBeInRange(4, 9_999);
        AccessTools.Field(typeof(ForecastDisplay), "shown").GetValue(null).ShouldBeNull();
    }

    /// <summary>
    ///     Something throws as the round is set up, or only as the hovered card is read. The card then has
    ///     no preview, and the round that fails leaves everyone in doubt.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(TurnLossCaps), nameof(TurnLossCaps.Counters), true)]
    [InlineData(typeof(CardPlays), nameof(CardPlays.Read), false)]
    public void AForecastThatCantStartCostsOnlyItself(Type type, string method, bool isRound)
    {
        using Fight fight = new();
        Harmony harmony = new("VanillaPlusUI.GameCode.Tests.Failing");
        harmony.Patch(AccessTools.Method(type, method), new HarmonyMethod(typeof(FeedTests), nameof(Throw)));

        try
        {
            Hover(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);
            Finish();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        ForecastDisplay.Refused.ShouldBe(Refusal.Unreadable);
        ForecastFeed.Last!.Creatures.Count.ShouldBe(2);
        ForecastFeed.Last.Creatures.Values.ShouldAllBe(c => c.NotPreviewed.Contains(ForecastRun.FAULT) == isRound);
    }

    private static void Throw()
    {
        throw new InvalidOperationException("broken");
    }

    [GameFact]
    public void AFrameNeverReadsNewCodeItself()
    {
        using Fight fight = new();
        Hover(null, null);
        ModelReader.Forget();

        OnFrame();

        ForecastFeed.Last.ShouldBeNull();
        Finish();

        ForecastFeed.Last.ShouldNotBeNull();
    }

    /// <summary>
    ///     A mod's rule of the run can go through all the mod's code in every hook.
    /// </summary>
    [GameFact]
    public void AFrameNeverFollowsARuleItself()
    {
        using Fight fight = new(rule: RuleTests.Added[0]);
        Hover(null, null);
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();
        KnownAnswers.Forget();

        OnFrame();

        ForecastFeed.Last.ShouldBeNull();
        KnownAnswers.AreComing().ShouldBeTrue();
        Finish();
        ForecastFeed.Last.ShouldNotBeNull();
    }

    [GameFact]
    public void AChangeThatNoRuleLooksAtAsksNothingAgain()
    {
        using Fight fight = new(2, rule: RuleTests.Added[0]);
        fight.Forecast();
        Fight.SetHp(fight.You, 50, 80);

        KnownAnswers.TryWith(() => ForecastService.TryForecast(longEnough)).ShouldBeTrue();
    }

    /// <summary>
    ///     Not everything that a card's reading rests on is noted. Any change therefore ends it.
    /// </summary>
    [GameFact]
    public void ACardIsReadInTheBackgroundAndAgainAfterAChange()
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        // The game makes a card's numbers the first time it draws the card.
        card.UpdateDynamicVarPreview(CardPreviewMode.Normal, fight.Enemies[0], card.DynamicVars);
        KnownAnswers.EndMoment();

        TryPreview().ShouldBeNull();
        SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();
        TryPreview().ShouldNotBeNull();

        KnownAnswers.EndMoment();

        TryPreview().ShouldBeNull();
        SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();

        ForecastRun? TryPreview()
        {
            ForecastRun? run = null;
            KnownAnswers.TryWith(() => run = ForecastService.StartPreview(card, fight.Enemies[0]));
            return run;
        }
    }

    /// <summary>
    ///     The mouse can come back to a card before anything has changed.
    /// </summary>
    [GameFact]
    public void ACardHoveredAgainIsNotForecastAgain()
    {
        using Fight fight = new(3);
        // The forecast takes many frames.
        for (int i = 0; i < 3; i++)
            fight.AddOrb(typeof(LightningOrb), 3);

        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        Hover(card, fight.Enemies[0]);
        Finish();
        ForecastFeed.EndPreview();
        Finish();

        ForecastFeed.Preview(card, fight.Enemies[0]);
        OnFrame();

        IsListening().ShouldBeFalse();
    }

    /// <summary>
    ///     The game can say more than once that the same card is hovered.
    /// </summary>
    [GameFact]
    public void ACardThatIsStillHoveredStartsNothingAndAllocatesNothing()
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        Creature enemy = fight.Enemies[0];
        Hover(card, enemy);
        Finish();

        long before = GC.GetAllocatedBytesForCurrentThread();
        ForecastFeed.Preview(card, enemy);

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
        IsListening().ShouldBeFalse();
    }

    /// <summary>
    ///     A round with orbs takes many frames, and a mouse can cross a card in each of them.
    /// </summary>
    [GameFact]
    public void ANewCardUnderTheMouseLeavesTheForecastOfTheRoundAlone()
    {
        using Fight fight = new(3);
        for (int i = 0; i < 3; i++)
            fight.AddOrb(typeof(LightningOrb), 3);

        CardModel[] cards =
        [
            fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Add(PileType.Hand, typeof(DefendIronclad)),
        ];
        Hover(null, null);
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();

        for (int frame = 0; frame < 1_000 && ForecastFeed.Last is null; frame++)
        {
            SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();
            ForecastFeed.Preview(cards[frame % 2], null);
            OnFrame();
        }

        ForecastFeed.Last.ShouldNotBeNull();
    }

    /// <summary>
    ///     The card kills the enemy that attacks too often to forecast.
    /// </summary>
    [GameFact]
    public void ARoundThatIsTooMuchWorkNeverTakesTheForecastOfACard()
    {
        using Fight fight = new(2);
        Creature enemy = fight.Enemies[0];
        fight.Attack(enemy, 1, ForecastRunner.MAX_EFFECTS + 1);
        Fight.SetHp(enemy, 1, 40);
        Hover(fight.Add(PileType.Hand, typeof(StrikeIronclad)), enemy);

        Finish();

        ForecastDisplay.Refused.ShouldBeNull();
        ForecastFeed.Last.ShouldBeNull();
    }

#if DEBUG
    /// <summary>
    ///     These lines tell a card that the forecast refused from one that it never looked at.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(TwinStrike), 3, "CARD.TWIN_STRIKE, ? asked for: the code for playing of CARD.TWIN_STRIKE")]
    [InlineData(typeof(DefendIronclad), 0, "CARD.DEFEND_IRONCLAD, no ? asked for: the game doesn't let you play it")]
    public void TheLogSaysOnceWhyACardHasNoPreview(Type type, int energy, string reason)
    {
        using Fight fight = new();
        ((HashSet<string>)AccessTools.Field(typeof(ForecastLog), "told").GetValue(null)!).Clear();
        fight.Me.PlayerCombatState!.Energy = energy;
        CardModel card = fight.Add(PileType.Hand, type);
        List<string> lines = [];
        Log.LogCallback += Listen;

        try
        {
            for (int hover = 0; hover < 2; hover++)
            {
                Hover(card, fight.TargetFor(card));
                Finish();
            }
        }
        finally
        {
            Log.LogCallback -= Listen;
        }

        lines.ShouldHaveSingleItem().ShouldContain(reason);

        void Listen(LogLevel level, string line, int skipFrames)
        {
            // There is no hand here to draw the mark on, which has a line of its own.
            if (line.Contains("asked for", StringComparison.Ordinal))
                lines.Add(line);
        }
    }

    /// <summary>
    ///     The others can still win the fight with cards that the forecast knew nothing of.
    /// </summary>
    [GameFact]
    public void ARoundIsComparedOnlyOnceEveryPlayerHasEndedTheirTurn()
    {
        using Fight fight = new(playerCount: 2);
        Hover(null, null);
        Finish();
        FieldInfo pending = AccessTools.Field(typeof(ForecastLog), "pending");
        pending.SetValue(null, null);
        CombatManager.Instance.PlayerEndedTurn += Note;

        try
        {
            CombatManager.Instance.SetReadyToEndTurn(fight.Me, true);
            pending.GetValue(null).ShouldBeNull();

            CombatManager.Instance.SetReadyToEndTurn(fight.Others.First().Player!, true);
            pending.GetValue(null).ShouldNotBeNull();
        }
        finally
        {
            CombatManager.Instance.PlayerEndedTurn -= Note;
            pending.SetValue(null, null);
        }

        static void Note(Player player, bool canBackOut)
        {
            AccessTools.Method(typeof(ForecastLog), "OnPlayerEndedTurn").Invoke(null, [player]);
        }
    }

    /// <summary>
    ///     Only the enemy with the Poison comes out wrong.
    /// </summary>
    [GameFact]
    public void ARoundThatComesOutWrongNamesWhatChangedTheCreature()
    {
        using Fight fight = new(2);
        Creature enemy = fight.Enemies[0];

        string log = PlayWithUnseenPoison(fight, enemy);

        log.ShouldContain("Result of round 1: MISMATCH");
        log.ShouldContain($"#{enemy.CombatId} HP 40 -> 37 by PoisonPower");
        log.ShouldNotContain($"#{fight.Enemies[1].CombatId} HP");
    }

    /// <summary>
    ///     Doom would kill the enemy after its attack, and the Poison does so before that. So its HP is
    ///     right, and your block isn't.
    /// </summary>
    [GameFact]
    public void AFightThatEndsWithOtherBlockThanForecastIsNoMatch()
    {
        using Fight fight = new(damage: 10);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 3, 40);
        fight.Give<DoomPower>(enemy, 3);
        fight.You.GainBlockInternal(12m);

        string log = PlayWithUnseenPoison(fight, enemy);

        log.ShouldContain("Result of round 1: BLOCK MISMATCH, only the HP fits, at 100%");
        log.ShouldContain("12 block, MISMATCH, forecast 80 HP 2 block");
    }

    /// <summary>
    ///     Plays a round in which <paramref name="enemy"/> is given 3 Poison once the forecast is made, and
    ///     returns what the log says of its result.
    /// </summary>
    private static string PlayWithUnseenPoison(Fight fight, Creature enemy)
    {
        ICombatState combat = enemy.CombatState!;
        List<string> lines = [];
        Hover(null, null);
        Finish();
        Log.LogCallback += Listen;
        CombatManager.Instance.PlayerEndedTurn += Note;

        try
        {
            fight.EndTurn();
            AccessTools.Method(typeof(ForecastLog), "OnPlayerActionsChanged").Invoke(null, [combat]);
            AccessTools.Method(typeof(ForecastLog), "OnTurnStarted").Invoke(null, [combat]);
        }
        finally
        {
            CombatManager.Instance.PlayerEndedTurn -= Note;
            Log.LogCallback -= Listen;
        }

        return string.Join("\n", lines);

        void Note(Player player, bool canBackOut)
        {
            AccessTools.Method(typeof(ForecastLog), "OnPlayerEndedTurn").Invoke(null, [player]);
            fight.Give<PoisonPower>(enemy, 3);
        }

        void Listen(LogLevel level, string line, int skipFrames)
        {
            if (line.Contains("Result of", StringComparison.Ordinal) || line.Contains("What changed", StringComparison.Ordinal))
                lines.Add(line);
        }
    }
#endif

    /// <summary>
    ///     Starts the feed again, as the game does once it has changed the fight, with
    ///     <paramref name="card"/> under the mouse.
    /// </summary>
    private static void Hover(CardModel? card, Creature? target)
    {
        if (card is null)
            ForecastFeed.EndPreview();
        else
            ForecastFeed.Preview(card, target);

        ForecastFeed.Restart();
    }

    /// <summary>
    ///     Runs frames until the feed has nothing left to do.
    /// </summary>
    internal static void Finish()
    {
        SpinWait.SpinUntil(ModelReader.KnowsFight, longEnough).ShouldBeTrue();

        for (int frame = 0; frame < 10_000 && IsListening(); frame++)
        {
            SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();
            OnFrame();
        }

        IsListening().ShouldBeFalse();
    }

    private static bool IsListening()
    {
        return (bool)AccessTools.Field(typeof(ForecastFeed), "listening").GetValue(null)!;
    }

    private static void OnFrame()
    {
        AccessTools.Method(typeof(ForecastFeed), "OnFrame").Invoke(null, null);
    }
}

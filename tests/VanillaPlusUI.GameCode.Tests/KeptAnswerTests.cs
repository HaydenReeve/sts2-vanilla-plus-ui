using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Potions;

using Shouldly;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Asks the game through <see cref="KnownAnswers.Keep"/>, and changes the fight between asks.
/// </summary>
public class KeptAnswerTests
{
    private static readonly TimeSpan longEnough = TimeSpan.FromSeconds(30);

    private int asked;

    [GameFact]
    public void TheGameIsAskedOnceUntilTheFightChanges()
    {
        using Fight fight = new();
        ICombatState combat = fight.You.CombatState!;

        KnownAnswers.TryWith(() => Ask(combat));
        KnownAnswers.TryWith(() => Ask(combat));
        asked.ShouldBe(1);

        KnownAnswers.EndMoment();
        KnownAnswers.TryWith(() => Ask(combat));
        asked.ShouldBe(2);
    }

    /// <summary>
    ///     Only the feed says when the fight changes, so nobody else gets an answer from before.
    /// </summary>
    [GameFact]
    public void NothingIsKeptForOtherCallers()
    {
        using Fight fight = new();
        ICombatState combat = fight.You.CombatState!;
        KnownAnswers.TryWith(() => Ask(combat));

        Ask(combat);
        Ask(combat);

        asked.ShouldBe(3);
    }

    [GameFact]
    public void NothingIsKeptThatRestsOnAnAnswerStillToCome()
    {
        using Fight fight = new();
        ICombatState combat = fight.You.CombatState!;
        int found = 0;

        KnownAnswers.TryWith(Step).ShouldBeFalse();
        found.ShouldBe(0);
        SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();

        KnownAnswers.TryWith(Step).ShouldBeTrue();
        found.ShouldBe(5);

        void Step()
        {
            found = KnownAnswers.Keep(
                combat,
                nameof(NothingIsKeptThatRestsOnAnAnswerStillToCome),
                () => KnownAnswers.Get(combat, nameof(found), 0, _ => 5)
            );
        }
    }

    /// <summary>
    ///     The answer rests on your block, and nothing else has to be asked again for a card.
    /// </summary>
    [GameTheory]
    [InlineData("_block", 2)]
    [InlineData("_currentHp", 1)]
    public void ACardAsksAgainOnlyWhenItChangesWhatTheAnswerRestsOn(string changed, int times)
    {
        using Fight fight = new();
        ICombatState combat = fight.You.CombatState!;
        Trace card = Trace.Empty with
        {
            Memory = Trace.Empty.Memory.SetItem(
                (fight.You, AccessTools.Field(typeof(Creature), changed)),
                CodeTracer.Unknown
            ),
        };

        Ask(Trace.Empty);
        Ask(card);
        Ask(card);

        asked.ShouldBe(times);

        void Ask(Trace before)
        {
            KnownAnswers.GetAfter(combat, before, nameof(Ask), 0, Find);
        }

        int Find(Reads reads)
        {
            reads.Note(fight.You, AccessTools.Field(typeof(Creature), "_block"));
            return ++asked;
        }
    }

    /// <summary>
    ///     The game says nothing of a potion that is thrown away, and a Fairy in a Bottle saves a life.
    /// </summary>
    [GameFact]
    public void APotionThatIsThrownAwaySavesNobody()
    {
        using Fight fight = new();
        fight.GivePotion(typeof(FairyInABottle)).Attack(fight.Enemies[0], 10, 1);
        Fight.SetHp(fight.You, 5, 80);
        KnownAnswers.EndMoment();
        HpAfter(fight).ShouldBeGreaterThan(0);

        fight.Me.DiscardPotionInternal(fight.Me.Potions.Single());

        HpAfter(fight).ShouldBe(0);
    }

    /// <summary>
    ///     The other mod gives every hit a number. It does the same for each of them, so its code is only
    ///     read again once something else has changed.
    /// </summary>
    [GameFact]
    public void ACountOfEveryHitAsksNothingAgain()
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, 1);
        HpAfter(fight).ShouldBe(fight.You.CurrentHp - 10);

        OtherMod.Numbered++;
        KnownAnswers.EndMoment();

        KnownAnswers.TryWith(() => ForecastService.TryForecast(longEnough)).ShouldBeTrue();
    }

    /// <summary>
    ///     Nothing acts on the first hit, which also takes back what the other mod waits for. It acts on
    ///     the second one all the same, if that comes with the other half of what it waits for.
    /// </summary>
    [GameTheory]
    [InlineData("third")]
    [InlineData("combo")]
    public void APatchThatTakesBackWhatItWaitsForIsStillAskedAgain(string changes)
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, 1);
        OtherMod.Changes = changes;
        OtherMod.Chosen = fight.You;
        OtherMod.Left.Add(1);
        (OtherMod.Numbered, OtherMod.Combo, OtherMod.IsArmed) = (1, 1, false);

        try
        {
            NotPreviewed().ShouldBe(0);

            (OtherMod.Numbered, OtherMod.IsArmed) = (2, true);
            KnownAnswers.EndMoment();

            NotPreviewed().ShouldBeGreaterThan(0);
        }
        finally
        {
            OtherMod.Changes = "";
            OtherMod.Left.Clear();
        }

        int NotPreviewed()
        {
            return After(fight).NotPreviewed.Count;
        }
    }

    /// <summary>
    ///     The game tells of a change a frame late, and no frame comes after the turn has ended.
    /// </summary>
    [GameFact]
    public void TheEndOfTheTurnAsksAgainAfterTheLastChange()
    {
        using Fight fight = new();
        ICombatState combat = fight.You.CombatState!;
        KnownAnswers.TryWith(() => Ask(combat));
        Traverse<Task?> late = Traverse
            .Create(CombatManager.Instance.StateTracker)
            .Field<Task?>("_combatStateChangedDeferredTask");
        Task? before = late.Value;
        late.Value = new TaskCompletionSource().Task;

        try
        {
            ForecastFeed.EndTurn(out _);
        }
        finally
        {
            late.Value = before;
        }

        KnownAnswers.TryWith(() => Ask(combat));
        asked.ShouldBe(2);
    }

    private void Ask(ICombatState combat)
    {
        KnownAnswers.Keep(combat, nameof(Ask), () => ++asked);
    }

    /// <summary>
    ///     Returns the HP that you are likeliest to end the round on, without a word to the forecast that
    ///     anything has changed.
    /// </summary>
    private static int HpAfter(Fight fight)
    {
        return After(fight).Likeliest.Hp;
    }

    private static CreatureForecast After(Fight fight)
    {
        ForecastResult? result = null;

        for (int i = 0; i < 100 && !KnownAnswers.TryWith(() => result = ForecastService.TryForecast(longEnough)); i++)
            SpinWait.SpinUntil(() => !KnownAnswers.AreComing(), longEnough).ShouldBeTrue();

        return result.ShouldNotBeNull().For(CreatureMap.IdOf(fight.You));
    }
}

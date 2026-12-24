using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Xunit;

using CardPlay = MegaCrit.Sts2.Core.Entities.Cards.CardPlay;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds beside another mod that patches the game's methods.
/// </summary>
public sealed class PatchTests : IDisposable
{
    public void Dispose()
    {
        OtherMod.Changes = "";
    }

    /// <summary>
    ///     The other mod's patches on hits, attacks, and this card only keep count, or have nothing to do.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad))]
    [InlineData(typeof(DefendIronclad))]
    [InlineData(typeof(IronWave))]
    [InlineData(typeof(Thunderclap))]
    public void AHarmlessPatchLeavesThePreview(Type type)
    {
        using Fight fight = new(2);
        CardModel card = fight.Add(PileType.Hand, type);
        int before = OtherMod.Hits;

        Comparison comparison = fight.Play(card, fight.TargetFor(card));

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
        Assert.True(OtherMod.Hits > before);
    }

    [GameTheory]
    [InlineData(typeof(DefendIronclad), "block")]
    [InlineData(typeof(StrikeIronclad), "weak")]
    [InlineData(typeof(StrikeIronclad), "attack")]
    [InlineData(typeof(StrikeIronclad), "damage")]
    [InlineData(typeof(Neutralize), "powers")]
    [InlineData(typeof(TwinStrike), "")]
    public void ACardThatAPatchChangesHasNoPreview(Type type, string changes)
    {
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, type);
        OtherMod.Changes = changes;

        Assert.NotNull(fight.Play(card, fight.TargetFor(card)).Refused);
    }

    [GameTheory]
    [InlineData("attack", "MONSTER.MOCK_ATTACK_MONSTER")]
    [InlineData("damage", "Damage")]
    [InlineData("turn", "MONSTER.MOCK_ATTACK_MONSTER")]
    public void ANumberIsInDoubtWhenAPatchChangesTheEnemiesTurn(string changes, string source)
    {
        using Fight fight = new();
        OtherMod.Changes = changes;

        Assert.Equal([source], fight.Play().Unread);
    }

    [GameFact]
    public void ARelicWhoseCodeIsPatchedIsMarked()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(FakeOrichalcum));

        Assert.Equal(["RELIC.FAKE_ORICHALCUM"], fight.Play().Unread);
    }
}

// Harmony finds these by their names.
// ReSharper disable UnusedMember.Local
/// <summary>
///     Stands for another mod. Its patches change the fight only while <see cref="Changes"/> says so.
/// </summary>
internal static class OtherMod
{
    public static string Changes { get; set; } = "";
    public static int Hits { get; private set; }

    public static void Load(Harmony harmony)
    {
        foreach (Type patch in new[]
                 {
                     typeof(Defend), typeof(Strike), typeof(MoreHits), typeof(Wave), typeof(CountHits),
                     typeof(Attacks), typeof(Losses), typeof(Turns), typeof(Amounts), typeof(FreeBlock),
                 })
            harmony.CreateClassProcessor(patch).Patch();
    }

    private static void Count()
    {
        Hits++;
    }

    [HarmonyPatch(typeof(DefendIronclad), "OnPlay")]
    private static class Defend
    {
        private static bool Prefix(DefendIronclad __instance, CardPlay cardPlay, ref Task __result)
        {
            if (Changes != "block")
                return true;

            __result = CreatureCmd.GainBlock(__instance.Owner.Creature, 9m, ValueProp.Move, cardPlay);
            return false;
        }
    }

    [HarmonyPatch(typeof(StrikeIronclad), "OnPlay")]
    private static class Strike
    {
        private static void Postfix(PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
        {
            if (Changes == "weak")
                __result = Weaken(__result, choiceContext, cardPlay.Target!);
        }

        private static async Task Weaken(Task before, PlayerChoiceContext context, Creature target)
        {
            await before;
            await PowerCmd.Apply<WeakPower>(context, target, 1, null, null);
        }
    }

    [HarmonyPatch(typeof(TwinStrike), "OnPlay", MethodType.Async)]
    private static class MoreHits
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            foreach (CodeInstruction instruction in code)
            {
                yield return instruction;

                if (instruction.operand is MethodInfo
                    {
                        Name: nameof(AttackCommand.WithHitCount),
                    })
                {
                    yield return new CodeInstruction(OpCodes.Ldc_I4_3);
                    yield return new CodeInstruction(OpCodes.Callvirt, instruction.operand);
                }
            }
        }
    }

    [HarmonyPatch(typeof(IronWave), "OnPlay", MethodType.Async)]
    private static class Wave
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            return code.Prepend(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(OtherMod), nameof(Count))));
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.DamageBlockInternal))]
    private static class CountHits
    {
        private static void Prefix(Creature __instance, out int __state)
        {
            __state = __instance.CurrentHp;
        }

        private static void Postfix(int __state)
        {
            if (__state >= 0)
                Count();
        }
    }

    [HarmonyPatch(typeof(AttackCommand), nameof(AttackCommand.Execute))]
    private static class Attacks
    {
        private static bool Prefix(AttackCommand __instance, ref Task<AttackCommand> __result)
        {
            if (Changes != "attack")
                return true;

            __result = Task.FromResult(__instance);
            return false;
        }

        private static void Postfix(ref Task<AttackCommand> __result)
        {
            __result = Watch(__result);
        }

        private static async Task<AttackCommand> Watch(Task<AttackCommand> attack)
        {
            AttackCommand done = await attack;
            Count();
            return done;
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.LoseHpInternal))]
    private static class Losses
    {
        private static void Prefix(ref decimal amount)
        {
            if (Changes == "damage")
                amount *= 2;
        }
    }

    [HarmonyPatch(typeof(Creature), nameof(Creature.TakeTurn))]
    private static class Turns
    {
        private static bool Prefix(ref Task __result)
        {
            if (Changes != "turn")
                return true;

            __result = Task.CompletedTask;
            return false;
        }
    }

    [HarmonyPatch(
        typeof(PowerCmd),
        nameof(PowerCmd.Apply),
        typeof(PlayerChoiceContext),
        typeof(PowerModel),
        typeof(Creature),
        typeof(decimal),
        typeof(Creature),
        typeof(CardModel),
        typeof(bool)
    )]
    private static class Amounts
    {
        private static void Prefix(Creature target, ref decimal amount)
        {
            if (Changes == "powers" && target.IsEnemy)
                amount++;
        }
    }

    [HarmonyPatch(typeof(FakeOrichalcum), nameof(FakeOrichalcum.BeforeSideTurnEnd))]
    private static class FreeBlock
    {
        private static void Postfix(FakeOrichalcum __instance, out Task __result)
        {
            __result = CreatureCmd.GainBlock(__instance.Owner.Creature, 1m, ValueProp.Unpowered, null);
        }
    }
}

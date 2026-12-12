using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Debug builds only: runs the start of the round through both the game's dispatchers and
///     <see cref="ListenerDispatch"/>, and logs every case where they differ, so drift from the game's
///     dispatch order shows in play.
/// </summary>
internal static class DispatchParity
{
    private const decimal PROBE = 10m;

    public static void Check(IRunState run, ICombatState combat)
    {
        Listeners lists = new([.. run.IterateHookListeners(combat)], [.. combat.IterateHookListeners()]);
        List<string> differences = new();
        int checks = 0;

        foreach (Creature dealer in combat.Creatures.Where(c => c.IsAlive))
        {
            foreach (Creature target in combat.Creatures.Where(c => c.IsAlive && c.Side != dealer.Side))
            {
                checks++;
                decimal game = Hook.ModifyDamage(
                    run,
                    combat,
                    target,
                    dealer,
                    PROBE,
                    ValueProp.Move,
                    null,
                    null,
                    ModifyDamageHookType.All,
                    CardPreviewMode.None,
                    out _
                );
                decimal ours = ListenerDispatch.ModifyDamage(lists.Run, target, dealer, PROBE, ValueProp.Move);
                Compare(differences, "damage", dealer, target, game, ours);

                game = Hook.ModifyHpLost(
                    run,
                    combat,
                    target,
                    PROBE,
                    ValueProp.Move,
                    dealer,
                    null,
                    DamagePreviewTiming.Immediate,
                    HpLossHookPhase.BeforeOsty | HpLossHookPhase.AfterOsty,
                    out _
                );
                ours = ListenerDispatch.ModifyHpLost(
                    lists.Run,
                    target,
                    PROBE,
                    ValueProp.Move,
                    dealer,
                    DamagePreviewTiming.Immediate,
                    HpLossHookPhase.BeforeOsty | HpLossHookPhase.AfterOsty,
                    []
                );
                Compare(differences, "HP lost", dealer, target, game, ours);

                Creature? gameShield = Hook.ModifyPreBlockDamageTarget(combat, target, PROBE, ValueProp.Move, dealer);
                Creature? ourShield = ListenerDispatch.RedirectBeforeBlock(
                    lists.Combat,
                    target,
                    PROBE,
                    ValueProp.Move,
                    dealer
                );
                Creature gameReceiver = Hook.ModifyUnblockedDamageTarget(combat, target, PROBE, ValueProp.Move, dealer);
                Creature ourReceiver = ListenerDispatch.RedirectUnblocked(
                    lists.Combat,
                    target,
                    PROBE,
                    ValueProp.Move,
                    dealer
                );

                if (gameShield != ourShield || gameReceiver != ourReceiver)
                {
                    differences.Add(
                        $"  redirect {dealer.Name} -> {target.Name}: game {gameShield?.Name}/{gameReceiver.Name}, ours {ourShield?.Name}/{ourReceiver.Name}"
                    );
                }
            }
        }

        if (differences.Count == 0)
            Log.Info($"[VanillaPlusUI] Dispatch parity holds across {checks} dealer and target pairs.");
        else
        {
            Log.Warn(
                $"[VanillaPlusUI] Dispatch parity broke in {differences.Count} cases:\n{string.Join("\n", differences)}"
            );
        }
    }

    private static void Compare(
        List<string> differences,
        string stage,
        Creature dealer,
        Creature target,
        decimal game,
        decimal ours
    )
    {
        if (game != ours)
            differences.Add($"  {stage} {dealer.Name} -> {target.Name}: game {game}, ours {ours}");
    }
}

using System.Reflection;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     Reads the game's commands for orbs, whatever code gives them.
/// </summary>
internal static class OrbCalls
{
    /// <summary>
    ///     Returns what <paramref name="command"/>, a call to <paramref name="method"/> of
    ///     <see cref="OrbCmd"/>, does to whose orbs, or <see langword="null"/> when the code doesn't say
    ///     for certain. A new orb that chance picks is one that it doesn't.
    /// </summary>
    public static OrbCommand? Read(MethodBase method, Command command)
    {
        object? orb = command["orb"];
        CreatureId? player = CreatureMap.TryIdOf((command["player"] as Player)?.Creature);
        Creature? target = command["target"] as Creature;

        switch (method.Name)
        {
            case nameof(OrbCmd.Channel) when player is
                    { } owner
                && (method.IsGenericMethod ? method.GetGenericArguments()[0] : (orb as Stub)?.Type) is
                    { } kind
                && kind.IsAssignableTo(typeof(OrbModel))
                && !kind.IsAbstract:
                return new ChannelOrb(owner, kind);

            case nameof(OrbCmd.EvokeNext) or nameof(OrbCmd.EvokeLast) when player is
                    { } owner
                && command["dequeue"] is int removes:
                return new EvokeOrb(owner, method.Name == nameof(OrbCmd.EvokeLast), removes != 0);

            case nameof(OrbCmd.Passive) when orb is OrbModel held
                && CreatureMap.TryIdOf(held.Owner.Creature) is
                    { } owner
                && (target is not null || command["target"] is null)
                && command["countAffectedByHooks"] is int repeats:
                return new TriggerOrb(owner, held, CreatureMap.TryIdOf(target), repeats != 0);

            case nameof(OrbCmd.AddSlots) or nameof(OrbCmd.RemoveSlots) when player is
                    { } owner
                && command.Amount is
                    { } amount:
                return new ChangeOrbSlots(owner, method.Name == nameof(OrbCmd.AddSlots) ? (int)amount : -(int)amount);

            default:
                return null;
        }
    }
}

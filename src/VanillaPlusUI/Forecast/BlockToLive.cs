using System.Collections.Generic;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Finds the Block that would save each player who dies in a finished forecast. It asks for that
///     forecast again with more Block, one player at a time. The number then accounts for everything
///     that the forecast does.
/// </summary>
internal sealed class BlockToLive
{
    private readonly Dictionary<CreatureId, (int Block, int Hp)> found = [];
    private readonly Queue<(CreatureId Who, LeastBlock Block)> left = new();
    private readonly (CardModel Card, Creature? Target)? preview;

    /// <summary>
    ///     How much more Block each player needs at least, and the HP they then end on. It has only the
    ///     players that Block can save.
    /// </summary>
    public IReadOnlyDictionary<CreatureId, (int Block, int Hp)> Found => found;

    /// <summary>Whether there is nothing left to find.</summary>
    public bool IsDone => left.Count == 0;

    /// <summary>
    ///     Queues a search for each of <paramref name="players"/> who dies in <paramref name="result"/>.
    ///     That is the round after <paramref name="preview"/>, or the round as it stands without one.
    /// </summary>
    public BlockToLive(
        ForecastResult result,
        IEnumerable<Creature> players,
        (CardModel Card, Creature? Target)? preview
    )
    {
        this.preview = preview;

        foreach (Creature player in players)
        {
            if (player.IsAlive
                && CreatureMap.TryIdOf(player) is
                    { } id
                && result.Creatures.GetValueOrDefault(id)?.Death is
                    { } death)
                left.Enqueue((id, new LeastBlock(death.Overkill + 1)));
        }
    }

    /// <summary>Starts the next forecast to try.</summary>
    public ForecastRun? Start()
    {
        (CreatureId who, LeastBlock block) = left.Peek();
        (CreatureId, int) more = (who, block.Next);
        return preview is var (card, target)
            ? ForecastService.StartPreview(card, target, more)
            : ForecastService.Start(null, null, [], more);
    }

    /// <summary>
    ///     Takes the result of the last trial forecast. Without a <paramref name="result"/>, the search
    ///     for that player ends and finds nothing.
    /// </summary>
    public void Tell(ForecastResult? result)
    {
        (CreatureId who, LeastBlock block) = left.Peek();

        if (result is not null)
        {
            block.Tell(result.For(who).WorstHp);
            if (block.Next > 0)
                return;
        }

        _ = left.Dequeue();
        if (block.Found is
            { } least)
            found[who] = least;
    }
}

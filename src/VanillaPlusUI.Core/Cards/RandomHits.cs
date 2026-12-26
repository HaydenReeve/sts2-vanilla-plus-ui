using System;
using System.Collections.Generic;
using System.Linq;

namespace VanillaPlusUI.Core.Cards;

/// <summary>
///     The hits of a card that each pick an enemy at random from several, so that only their total is
///     sure.
/// </summary>
/// <param name="Hits">
///     The damage of the hits in the order they land, each with how many of it there are.
/// </param>
public sealed record RandomHits(IReadOnlyList<(int Damage, int Times)> Hits)
{
    /// <summary>
    ///     The damage of the hits and their total, as in <c>5x5 (25)</c>, or <see langword="null"/> for a
    ///     single hit, which the card already tells.
    /// </summary>
    public string? Text => Hits.Sum(h => h.Times) > 1
        ? $"{string.Join(" + ", Hits.Select(h => $"{h.Damage}x{h.Times}"))} ({Hits.Sum(h => h.Damage * h.Times)})"
        : null;

    /// <summary>
    ///     Returns the random hits among <paramref name="steps"/>, or <see langword="null"/> when the card
    ///     has none, or fewer than two <paramref name="enemies"/> are there to pick from.
    ///     <paramref name="damageOf"/> returns the damage of one hit before it has a target.
    /// </summary>
    public static RandomHits? Of(IReadOnlyList<CardStep>? steps, int enemies, Func<CardDamage, int> damageOf)
    {
        List<(int Damage, int Times)> hits = [];
        IEnumerable<CardDamage> random = steps?.OfType<CardDamage>() ?? [];

        foreach (CardDamage step in random.Where(s => s.FromCard && s.Target == CardTarget.RandomEnemy && s.Hits > 0))
        {
            int damage = damageOf(step);
            if (hits is [.., var (last, times)] && last == damage)
                hits[^1] = (damage, times + step.Hits);
            else
                hits.Add((damage, step.Hits));
        }

        return enemies > 1 && hits.Count > 0 ? new RandomHits(hits) : null;
    }
}

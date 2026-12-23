using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     How far a creature's block goes against the attacks of the round.
/// </summary>
/// <param name="Now">The block the creature has.</param>
/// <param name="Coming">
///     The block it still gains before the enemies attack.
/// </param>
/// <param name="Through">
///     The attack damage that gets past both, or zero when they stop all of it.
/// </param>
public readonly record struct BlockCover(int Now, int Coming, int Through)
{
    /// <summary>
    ///     The most a shield fills to while anything gets through. The gap then reaches the shield's
    ///     shoulders, so 23 block against 24 damage still looks short on a shield 40 pixels wide.
    /// </summary>
    private const float SHORT = 0.8f;

    /// <summary>
    ///     How far up the shield the block reaches once <see cref="Coming"/> has arrived. It is 1 only
    ///     when nothing gets through.
    /// </summary>
    public float Level => HeightOf(Now + Coming);

    /// <summary>
    ///     How far up the shield the block the creature has now reaches. It is 0 when all of it is still
    ///     to come.
    /// </summary>
    public float Held => Now == 0 && Coming > 0 ? 0f : HeightOf(Now);

    /// <summary>
    ///     Measures <paramref name="now"/> and <paramref name="coming"/> against the attacks on
    ///     <paramref name="behind"/>, which holds everyone the block protects: the creature, and the
    ///     summons that share its block.
    /// </summary>
    public static BlockCover Of(int now, int coming, IEnumerable<CreatureForecast> behind)
    {
        return new BlockCover(now, coming, behind.Sum(ThroughTo));
    }

    /// <summary>
    ///     Returns the cover after <paramref name="gained"/> block has arrived, against the same attacks.
    /// </summary>
    public BlockCover Land(int gained)
    {
        return this with { Now = Now + gained, Coming = Coming - gained };
    }

    /// <summary>
    ///     Returns the attack damage in the likeliest outcome. When that is none, it returns the most that
    ///     any outcome lets through, because a whole shield has to mean that nothing can.
    /// </summary>
    private static int ThroughTo(CreatureForecast forecast)
    {
        int likeliest = ThroughIn(forecast.Likeliest);
        return likeliest > 0 ? likeliest : forecast.Outcomes.Max(ThroughIn);
    }

    private static int ThroughIn(HpOutcome outcome)
    {
        int attack = outcome.HpLosses.Where(l => l.Source == HpLoss.ATTACK).Sum(l => l.Amount);
        return attack > 0 ? attack + outcome.Overkill : 0;
    }

    private float HeightOf(int block)
    {
        return Through == 0 ? 1f : (SHORT * block) / (Now + Coming + Through);
    }
}

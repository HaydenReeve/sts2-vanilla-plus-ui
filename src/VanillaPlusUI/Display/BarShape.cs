using System;

namespace VanillaPlusUI.Display;

/// <summary>
///     Where HP ends on a health bar, in the bar's own pixels from its left end.
/// </summary>
/// <param name="Width">The width of the bar.</param>
/// <param name="Hp">The HP the creature has now.</param>
/// <param name="MaxHp">The most HP it can have.</param>
internal readonly record struct BarShape(float Width, int Hp, int MaxHp)
{
    /// <summary>
    ///     Where the bar's fill starts. The fill comes to a point this long at each end.
    /// </summary>
    public const float LEFT = 5f;

    /// <summary>
    ///     The least that the game fills the bar of a living creature.
    /// </summary>
    private const float ALIVE = 12f;

    /// <summary>
    ///     The least of the fill that is drawn as lost, so that a loss of 1 HP can be seen.
    /// </summary>
    private const float LEAST_LOSS = 6f;

    /// <summary>
    ///     The least of the fill that is drawn as uncertain.
    /// </summary>
    private const float LEAST_DOUBT = 8f;

    /// <summary>
    ///     The least of the bar that a gain fills.
    /// </summary>
    private const float LEAST_GAIN = 7f;

    /// <summary>
    ///     Where the HP the creature has now ends.
    /// </summary>
    public float End => EndOfFill(Hp);

    /// <summary>
    ///     Returns where the game's fill for <paramref name="hp"/> ends.
    /// </summary>
    public float EndOfFill(int hp)
    {
        return LEFT + Math.Max(ALIVE, ((Width - (2f * LEFT)) * hp) / MaxHp);
    }

    /// <summary>
    ///     Returns where the <paramref name="hp"/> that is left ends. It is before the fill starts when
    ///     none is.
    /// </summary>
    public float EndOf(int hp)
    {
        if (hp <= 0)
            return LEFT - 1f;

        if (hp >= Hp)
            return End;

        float left = LEFT + (((Width - (2f * LEFT)) * hp) / MaxHp);
        return Math.Min(Math.Max(left, Math.Min(ALIVE, End - LEFT)), End - LEAST_LOSS);
    }

    /// <summary>
    ///     Returns where a gain up to <paramref name="hp"/> ends, which is never past the end of the bar.
    /// </summary>
    public float EndOfGain(int hp)
    {
        return Math.Min(Math.Max(EndOfFill(hp), End + LEAST_GAIN), Width - LEFT);
    }

    /// <summary>
    ///     Returns where <paramref name="best"/> HP ends, which chance decides between it and
    ///     <paramref name="worst"/>.
    /// </summary>
    public float EndOfDoubt(int worst, int best)
    {
        return best > worst ? Math.Max(EndOf(best), EndOf(worst) + LEAST_DOUBT) : EndOf(worst);
    }
}

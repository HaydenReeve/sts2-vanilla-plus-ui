namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     Why a finished run has no forecast, which is not the same as a card that changes nothing.
/// </summary>
public enum Refusal
{
    /// <summary>
    ///     Something it needed can't be read for certain. See <see cref="ForecastRun.NotPreviewed"/>.
    /// </summary>
    Unreadable,

    /// <summary>
    ///     The round has too many effects or outcomes to work through.
    /// </summary>
    TooMuchWork,
}

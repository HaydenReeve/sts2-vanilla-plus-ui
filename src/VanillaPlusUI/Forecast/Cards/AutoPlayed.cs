using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     How something in the round plays a card by itself, in place of its owner.
/// </summary>
/// <param name="Before">
///     What the model that plays the card has written down by then, which is all in its
///     <see cref="Trace.Memory"/>.
/// </param>
/// <param name="HasChanges">
///     Whether the round has changed anyone's HP, block, or powers by then, so that the live fight no
///     longer answers for those.
/// </param>
/// <param name="HasSamePiles">
///     Whether every card is surely still in the pile that it is in now.
/// </param>
internal sealed record AutoPlayed(Trace Before, bool HasChanges, bool HasSamePiles)
{
    /// <summary>
    ///     What comes before the card for the reader of its code. See <see cref="EarlierChanges"/>.
    /// </summary>
    public Trace Start => HasChanges ? Before with { Steps = [new EarlierChanges()] } : Before;
}

/// <summary>
///     A step that stands for all that the round has changed in HP, block, and powers before the card is
///     played, while its code is read.
/// </summary>
internal sealed record EarlierChanges;

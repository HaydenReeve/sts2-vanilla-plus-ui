using System;

using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     The ledger's power keys: each power's model identifier, so powers from other mods key the same
///     way.
/// </summary>
internal static class PowerKeys
{
    /// <summary>
    ///     Returns the key of <paramref name="power"/>.
    /// </summary>
    public static string Of(PowerModel power)
    {
        return power.Id.ToString();
    }

    /// <summary>
    ///     Returns the key of the power <typeparamref name="T"/>.
    /// </summary>
    public static string Of<T>() where T : PowerModel
    {
        return Known<T>.Key;
    }

    /// <summary>
    ///     Returns the key for a number that <paramref name="model"/> keeps to itself, which the ledger
    ///     holds beside its owner's powers.
    /// </summary>
    public static string Note(AbstractModel model, string name)
    {
        return $"{model.Id} {name}";
    }

    /// <summary>
    ///     Whether <paramref name="key"/> names a <see cref="Note"/> rather than a power.
    /// </summary>
    public static bool IsNote(string key)
    {
        return key.Contains(' ', StringComparison.Ordinal);
    }

    /// <summary>
    ///     Returns the game's own unchanging model of the power with <paramref name="key"/>.
    /// </summary>
    public static PowerModel ModelOf(string key)
    {
        return ModelDb.GetById<PowerModel>(ModelId.Deserialize(key));
    }

    /// <inheritdoc cref="ModelOf(string)"/>
    public static PowerModel ModelOf(Type power)
    {
        return ModelDb.GetById<PowerModel>(ModelDb.GetId(power));
    }

    /// <summary>
    ///     The game writes an identifier out from the class's name each time it is asked, so this keeps
    ///     it.
    /// </summary>
    private static class Known<T> where T : PowerModel
    {
        /// <summary>
        ///     The identifier of <typeparamref name="T"/>.
        /// </summary>
        public static readonly string Key = ModelDb.GetId<T>().ToString();
    }
}

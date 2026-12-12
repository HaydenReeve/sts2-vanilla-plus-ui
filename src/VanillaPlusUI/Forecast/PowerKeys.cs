using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     The ledger's power keys: each power's model identifier, so powers from other mods key the same
///     way.
/// </summary>
internal static class PowerKeys
{
    public static string Of(PowerModel power)
    {
        return power.Id.ToString();
    }

    public static string Of<T>() where T : PowerModel
    {
        return ModelDb.GetId<T>().ToString();
    }
}

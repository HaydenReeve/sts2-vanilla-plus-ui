using MegaCrit.Sts2.Core.Modding;

namespace VanillaPlusUI;

/// <summary>
///     Remembers between sessions whether the player has the forecast on.
/// </summary>
internal static class SavedSwitch
{
    private const string FILE = "switch.txt";
    private const string OFF = "off";
    private const string ON = "on";

    /// <summary>
    ///     Whether the player switched the forecast off and hasn't switched it on again since.
    /// </summary>
    public static bool IsOff => Storage.ReadText(FILE) == OFF;

    private static ModStorage Storage => ModStorage.For("VanillaPlusUI");

    public static void Save(bool isOn)
    {
        _ = Storage.WriteText(FILE, isOn ? ON : OFF);
    }
}

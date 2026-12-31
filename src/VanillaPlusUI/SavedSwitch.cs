using MegaCrit.Sts2.Core.Modding;

namespace VanillaPlusUI;

/// <summary>
///     Remembers one of the player's choices between sessions, in the file named
///     <paramref name="file"/>.
/// </summary>
internal sealed class SavedSwitch(string file)
{
    private const string OFF = "off";
    private const string ON = "on";

    /// <summary>
    ///     What the player chose last, or <see langword="null"/> when they never have.
    /// </summary>
    public bool? IsOn => Storage.ReadText(file) switch
    {
        ON => true,
        OFF => false,
        _ => null,
    };

    private static ModStorage Storage => ModStorage.For("VanillaPlusUI");

    public void Save(bool isOn)
    {
        // An old choice must not come back in the next launch because the new one couldn't be written.
        if (!Storage.WriteText(file, isOn ? ON : OFF))
            _ = Storage.Delete(file);
    }
}

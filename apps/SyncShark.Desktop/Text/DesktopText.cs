namespace Massdex.SyncShark.Desktop.Text;

/// <summary>
/// Desktop's entry to the shared wording table (<see cref="ClientText"/>), kept for its existing callers.
/// </summary>
public static class DesktopText
{
    /// <summary>The wording for one key, or the key itself when it is missing.</summary>
    public static string Get(string key) => ClientText.Get(key);

    /// <summary>The wording for one key, or null when the table has none.</summary>
    public static string? Find(string key) => ClientText.Strings.GetValueOrDefault(key);

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments) => ClientText.Format(key, arguments);

    /// <summary>The Desktop's word for its own side, passed to the shared folder and first-sync wording.</summary>
    internal static string Device => Get("PcNoun");

    /// <summary>Where the Desktop puts removed PC files, passed to the shared folder and first-sync wording.</summary>
    internal static string Bin => Get("RecycleBin");
}

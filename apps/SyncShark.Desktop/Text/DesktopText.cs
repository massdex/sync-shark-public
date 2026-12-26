namespace Massdex.SyncShark.Desktop.Text;

/// <summary>The Desktop's own words that the shared wording takes.</summary>
public static class DesktopText
{
    /// <summary>The Desktop's word for its own side, passed to the shared folder and first-sync wording.</summary>
    internal static string Device => ClientText.Get(ClientKey.LocalDeviceNoun);

    /// <summary>Where the Desktop puts removed PC files, passed to the shared folder and first-sync wording.</summary>
    internal static string Bin => ClientText.Get(ClientKey.LocalRecoveryBin);
}

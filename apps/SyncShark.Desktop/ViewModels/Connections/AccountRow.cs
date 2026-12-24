using SyncShark.Dropbox;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Display facts for one stable connection; an absent account has no confirmed status.</summary>
public sealed record AccountRow(string Id, AccountInfo? Facts, int PairCount)
{
    /// <summary>The account's readable name, or its ID while no facts are known.</summary>
    public string Title => Facts == null ? Id : AccountName.Readable(Facts);
    /// <summary>The storage service's name.</summary>
    public string Provider => Facts?.Provider switch
    {
        DropboxProtocol.ProviderId => ClientText.Get(ClientKey.Dropbox),
        { } other => other,
        null => ClientText.Get(ClientKey.Unavailable),
    };
    /// <summary>The storage service's glyph name.</summary>
    public string Icon => Facts?.Provider == DropboxProtocol.ProviderId ? DropboxProtocol.ProviderId : "cloud";
    /// <summary>Used and total space for the Files list.</summary>
    public string Space => ClientText.FormatSpace(ClientKey.FilesSpaceFormat, Facts?.UsedBytes, Facts?.TotalBytes);
    /// <summary>Whether the account is configured.</summary>
    public string Status => ClientText.Get(Facts == null ? ClientKey.Unavailable : ClientKey.AccountConfigured);
    /// <summary>Used and total space for the account card.</summary>
    public string Storage => ClientText.FormatSpace(ClientKey.AccountStorageFormat, Facts?.UsedBytes, Facts?.TotalBytes);
    /// <summary>The plan the storage service reports.</summary>
    public string Plan => Facts?.AccountType ?? ClientText.Get(ClientKey.Unavailable);
}

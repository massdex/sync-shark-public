using SyncShark.Dropbox;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Display facts for one stable connection; an absent account has no confirmed status.</summary>
public sealed record AccountRow(string Id, AccountInfo? Facts, int PairCount)
{
    /// <summary>The account's readable name, or general words while none is known.</summary>
    public string Title => AccountName.Readable(Facts ?? new(Id));
    /// <summary>Drive is browse-only and never participates in file or pair selectors.</summary>
    public bool IsGoogle => Google(Facts);
    internal static bool Google(AccountInfo? account) => account?.Provider == CliSyntax.GoogleService;
    /// <summary>Only the open account owns a chooser.</summary>
    public DriveFolderPicker? Picker { get; init; }
    /// <summary>The storage service's name.</summary>
    public string Provider => IsGoogle ? ClientText.Get(ClientKey.GoogleDrive) : Facts?.Provider switch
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
    public string Status => IsGoogle && Facts?.Verified != true
        ? global::SyncShark.Core.Contracts.Text.Get(Facts?.Verified == false ? TextKey.GoogleReconnect : TextKey.GoogleUnavailable)
        : ClientText.Get(Facts == null ? ClientKey.Unavailable : ClientKey.AccountConfigured);
    /// <summary>Used and total space for the account card.</summary>
    public string Storage => ClientText.FormatSpace(ClientKey.AccountStorageFormat, Facts?.UsedBytes, Facts?.TotalBytes);
    /// <summary>The plan the storage service reports.</summary>
    public string Plan => Facts?.AccountType ?? ClientText.Get(ClientKey.Unavailable);
}

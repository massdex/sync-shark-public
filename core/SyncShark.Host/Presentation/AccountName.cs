using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>The name every client shows for a connected account.</summary>
public static class AccountName
{
    /// <summary>The provider's display name, or "Dropbox Account" when the name is missing or is an email address.</summary>
    public static string Readable(AccountInfo account) =>
        string.IsNullOrWhiteSpace(account.DisplayName) || System.Net.Mail.MailAddress.TryCreate(account.DisplayName, out _) ? ClientText.Get(ClientKey.ConnectionsDropboxAccount) : account.DisplayName;

    /// <summary>The known readable name of a connection ID, otherwise "Dropbox Account".</summary>
    public static string Label(IReadOnlyDictionary<string, string>? names, string id) => names?.GetValueOrDefault(id) ?? ClientText.Get(ClientKey.ConnectionsDropboxAccount);

    /// <summary>The label where the user picks an account: one without a readable name shows its ID too, so that two of them can be told apart.</summary>
    public static string Choice(IReadOnlyDictionary<string, string>? names, string id) =>
        Label(names, id) is var name && name == ClientText.Get(ClientKey.ConnectionsDropboxAccount) ? ClientText.Format(ClientKey.ConnectionsDropboxAccountId, id) : name;
}

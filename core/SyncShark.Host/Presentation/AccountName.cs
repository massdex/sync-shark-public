using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>The name every client shows for a connected account.</summary>
public static class AccountName
{
    /// <summary>The provider's display name, or the connection ID when the name is missing or is an email address.</summary>
    public static string Readable(AccountInfo account) =>
        string.IsNullOrWhiteSpace(account.DisplayName) || System.Net.Mail.MailAddress.TryCreate(account.DisplayName, out _) ? account.Id : account.DisplayName;

    /// <summary>The known readable name of a connection ID, otherwise the ID, so that two accounts can always be told apart.</summary>
    public static string Label(IReadOnlyDictionary<string, string>? names, string id) => names?.GetValueOrDefault(id) ?? id;
}

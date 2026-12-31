using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>One answer to either first-sync question: its wire value and the words the dialog shows for it.</summary>
public sealed record FirstSyncOption(string Value, string Text)
{
    /// <summary>The answers to "when the same file differs".</summary>
    internal static readonly FirstSyncOption[] Differs = Options(ClientKey.Dropbox), DriveDiffers = Options(ClientKey.GoogleDrive);
    private static FirstSyncOption[] Options(ClientKey service) => FirstSyncChoice.Differs.Select(rule =>
        new FirstSyncOption(FirstSyncChoice.DiffersValue(rule), FirstSyncChoice.DiffersText(rule, DesktopText.Device, service))).ToArray();
    /// <summary>The answers to "for items on only one side".</summary>
    internal static readonly FirstSyncOption[] OneSide = FirstSyncChoice.OneSide.Select(value => new FirstSyncOption(value, FirstSyncChoice.OneSideText(value))).ToArray();
    // Not public: the record's text lists every public member, and an answer to the other question has no rule.
    /// <summary>The engine's rule for an answer to "when the same file differs".</summary>
    internal FirstRunPolicy Rule => FolderStateChange.Policy(FolderStateChange.DiffersChoices, Value);
}

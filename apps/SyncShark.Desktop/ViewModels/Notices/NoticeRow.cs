using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>A current notice as presented in a list or the shared detail panel.</summary>
public sealed record NoticeRow(NoticeTarget Target,AsyncRelayCommand? OpenPairCommand, NoticesViewModel? Actions = null)
{
    /// <summary>Words about the list in place of a notice, or null.</summary>
    internal string? Note { get; init; }
    public string PairName => Target.PairName;
    /// <summary>The version offered by this row, independent of the page filter.</summary>
    public ClientKey Service { get; init; } = ClientKey.Dropbox;
    public string Title => Note ?? (FileName is { Length: > 0 } name ? name : ClientText.Get(ClientKey.Notices));
    public string? Subtitle => string.IsNullOrEmpty(Target.Item.Path) || Target.Item.Path == FileName ? Target.Item.Text :
        string.IsNullOrEmpty(Target.Item.Text) ? Target.Item.Path : Target.Item.Text + ": " + Target.Item.Path;
    public string? FileName => Path.GetFileName(Target.Item.Path);
    public bool IsUnlinked => Actions?.SyncAgain.CanExecute(Target)==true;
    /// <summary>Whether the row's menu has Retry: the notice offers it, whether or not its pair can run it now.</summary>
    public System.Windows.Visibility RetryVisibility => Actions != null && NoticeOffer.Row(Target.Item, Target.Hidden, NoticeOffer.Retry) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    /// <summary>The stop action names the kind reported by the inventory.</summary>
    public NoticeActionDisplay Mute => Target.Item.IsFolder ? NoticeActionDisplay.MuteFolder : NoticeActionDisplay.MuteFile;
    /// <summary>What the detail panel offers for an unlinked folder.</summary>
    public IEnumerable<NoticeButton> UnlinkedActions => Actions is { } view ? NoticeActionDisplay.All.Where(a => a.ForUnlinked).Select(a => new NoticeButton(a, view, Target)) : [];
    public string IconName => Note == null ? "attention" : "info";
    internal Func<string, AsyncRelayCommand>? PathLink { get; init; }
    public IEnumerable<Field> DetailFields
    {
        get
        {
            var item = Target.Item;
            if (item.Code != global::SyncShark.Core.Contracts.Text.MutedItemCode) yield return new(ClientText.Get(ClientKey.Pair), PairName);
            if (!string.IsNullOrEmpty(item.Path)) yield return new(ClientText.Get(ClientKey.RelativePathTitle), item.Path, PathLink?.Invoke(item.Path));
            if (!string.IsNullOrEmpty(item.Text)) yield return new(ClientText.Get(ClientKey.NoticeReason), item.Detail == null ? item.Text : item.Text + Environment.NewLine + item.Detail);
            if (item.Attempts is int attempts) yield return new(ClientText.Get(ClientKey.NoticeAttempts), attempts.ToString());
            if (item.NextRetryMs is long ms && ms > 0 && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                yield return new(ClientText.Get(ClientKey.NoticeNextRetry), DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("G"));
            if (!string.IsNullOrEmpty(item.Version)) yield return new(ClientText.Get(ClientKey.NoticeVersion), item.Version);
        }
    }
}

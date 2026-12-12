using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using Field = Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.Field;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>A current notice as presented in a list or the shared detail panel.</summary>
public sealed record NoticeRow(NoticeTarget Target,AsyncRelayCommand? OpenPairCommand, NoticesViewModel? Actions = null)
{
    public string PairName => Target.PairName;
    public string Title => FileName is { Length: > 0 } name ? name : ClientText.Get(ClientKey.Notices);
    public string? Subtitle => string.IsNullOrEmpty(Target.Item.Path) || Target.Item.Path == FileName ? Target.Item.Text :
        string.IsNullOrEmpty(Target.Item.Text) ? Target.Item.Path : Target.Item.Text + ": " + Target.Item.Path;
    public string? FileName => Path.GetFileName(Target.Item.Path);
    public bool IsUnlinked => Actions?.SyncAgain.CanExecute(Target)==true;
    public string IconName => "attention";
    internal Func<string, AsyncRelayCommand>? CopyPath { get; init; }
    public IEnumerable<Field> DetailFields
    {
        get
        {
            var item = Target.Item;
            yield return new(ClientText.Get(ClientKey.Pair), PairName);
            if (!string.IsNullOrEmpty(item.Path)) yield return new(ClientText.Get(ClientKey.RelativePathTitle), item.Path, CopyPath?.Invoke(item.Path));
            if (!string.IsNullOrEmpty(item.Text)) yield return new(ClientText.Get(ClientKey.NoticeReason), item.Text);
            if (item.Attempts is int attempts) yield return new(ClientText.Get(ClientKey.NoticeAttempts), attempts.ToString());
            if (item.NextRetryMs is long ms && ms > 0 && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                yield return new(ClientText.Get(ClientKey.NoticeNextRetry), DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("G"));
            if (!string.IsNullOrEmpty(item.Version)) yield return new(ClientText.Get(ClientKey.NoticeVersion), item.Version);
        }
    }
}

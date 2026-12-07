using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using Field = Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.Field;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>A current notice as presented in a list or the shared detail panel.</summary>
public sealed record NoticeRow(NoticeTarget Target,AsyncRelayCommand? OpenPairCommand)
{
    public string PairName => Target.PairName;
    public string Title => FileName is { Length: > 0 } name ? name : DesktopText.Get("Notices");
    public string? Subtitle => string.IsNullOrEmpty(Target.Item.Path) || Target.Item.Path == FileName ? Target.Item.Text :
        string.IsNullOrEmpty(Target.Item.Text) ? Target.Item.Path : Target.Item.Text + " — " + Target.Item.Path;
    public string? FileName => Path.GetFileName(Target.Item.Path);
    public string IconName => "attention";
    internal Func<string, AsyncRelayCommand>? CopyPath { get; init; }
    public IEnumerable<Field> DetailFields
    {
        get
        {
            var item = Target.Item;
            yield return new(DesktopText.Get("Pair"), PairName, OpenPairCommand);
            if (!string.IsNullOrEmpty(item.Path)) yield return new(DesktopText.Get("RelativePath"), item.Path, CopyPath?.Invoke(item.Path));
            if (!string.IsNullOrEmpty(item.Text)) yield return new(DesktopText.Get("NoticeReason"), item.Text);
            if (item.Code is { } code && Enum.TryParse<TextKey>(code, out var key) && key.ToString() == code &&
                global::SyncShark.Core.Contracts.Text.All.TryGetValue(key, out var template))
            {
                // The host owns interpolated reasons; never expose template placeholders as code labels.
                if (!template.Contains('{') && template != item.Text)
                    yield return new(DesktopText.Get("NoticeCode"), template);
            }
            if (item.Attempts is int attempts) yield return new(DesktopText.Get("NoticeAttempts"), attempts.ToString());
            if (item.NextRetryMs == 0 && !string.IsNullOrEmpty(item.Path)) yield return new(DesktopText.Get("NoticeNextRetry"), DesktopText.Get("NoticeDueNow"));
            else if (item.NextRetryMs is long ms && ms > 0 && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                yield return new(DesktopText.Get("NoticeNextRetry"), DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("G"));
            if (!string.IsNullOrEmpty(item.Version)) yield return new(DesktopText.Get("NoticeVersion"), item.Version);
        }
    }
}

using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using Field = Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.Field;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>A current notice as presented in a list or the shared detail panel.</summary>
public sealed record NoticeRow(NoticeTarget Target,AsyncRelayCommand? OpenPairCommand, NoticesViewModel? Actions = null)
{
    public string PairName => Target.PairName;
    public string Title => FileName is { Length: > 0 } name ? name : DesktopText.Get("Notices");
    public string? Subtitle => string.IsNullOrEmpty(Target.Item.Path) || Target.Item.Path == FileName ? Target.Item.Text :
        string.IsNullOrEmpty(Target.Item.Text) ? Target.Item.Path : Target.Item.Text + ": " + Target.Item.Path;
    public string? FileName => Path.GetFileName(Target.Item.Path);
    public bool IsUnlinked => Actions?.SyncAgain.CanExecute(Target)==true;
    public string IconName => "attention";
    internal Func<string, AsyncRelayCommand>? CopyPath { get; init; }
    /// <summary>The expanded group whose page holds this row; null for the pair row.</summary>
    public NoticeGroup? Group { get; init; }
    public bool Tickable => Group != null;
    /// <summary>Ticked rows are what a group button acts on; the group keeps the ticks so the row stays a value.</summary>
    public bool Ticked { get => Group?.IsTicked(this) == true; set => Group?.Tick(this, value); }
    public IEnumerable<Field> DetailFields
    {
        get
        {
            var item = Target.Item;
            yield return new(DesktopText.Get("Pair"), PairName);
            if (!string.IsNullOrEmpty(item.Path)) yield return new(DesktopText.Get("RelativePath"), item.Path, CopyPath?.Invoke(item.Path));
            if (!string.IsNullOrEmpty(item.Text)) yield return new(DesktopText.Get("NoticeReason"), item.Text);
            if (item.Attempts is int attempts) yield return new(DesktopText.Get("NoticeAttempts"), attempts.ToString());
            if (item.NextRetryMs is long ms && ms > 0 && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                yield return new(DesktopText.Get("NoticeNextRetry"), DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("G"));
            if (!string.IsNullOrEmpty(item.Version)) yield return new(DesktopText.Get("NoticeVersion"), item.Version);
        }
    }
}

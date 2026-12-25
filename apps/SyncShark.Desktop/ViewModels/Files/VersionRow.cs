using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>Describes a historical version and its download and restore commands.</summary>
public sealed record VersionRow(string Label, AsyncRelayCommand Download, AsyncRelayCommand Restore);

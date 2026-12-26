using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>Describes one selection action and the command that performs it.</summary>
public sealed record ActionEntry(string Label, string Icon, AsyncRelayCommand Command);

using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>One first-sync choice and the words the dialog shows for it.</summary>
public sealed record FirstSyncOption(FirstSyncRule Rule, string Text);

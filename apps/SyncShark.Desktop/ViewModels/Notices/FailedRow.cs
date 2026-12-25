using Massdex.SyncShark.Desktop.Presentation;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>Pairs a preserved save with commands to copy its path or open its location.</summary>
public sealed record FailedRow(FailedSaveRow Save, AsyncRelayCommand Copy, AsyncRelayCommand Open);

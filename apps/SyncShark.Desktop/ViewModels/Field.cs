using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>One labelled fact in the details panel, with the action its value offers.</summary>
public sealed record Field(string Label,string Value,AsyncRelayCommand? Command=null);

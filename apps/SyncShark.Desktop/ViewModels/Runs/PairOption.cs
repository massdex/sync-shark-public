namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One pair in the Runs screen's filter.</summary>
public sealed record PairOption(string PairId, string Name, bool HasFixtureData);

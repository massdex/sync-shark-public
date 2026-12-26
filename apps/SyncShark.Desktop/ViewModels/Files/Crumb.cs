namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>One step of the path bar: its name, the place it opens and whether it is the shown place.</summary>
public sealed record Crumb(string Title, Location Location, bool Current);

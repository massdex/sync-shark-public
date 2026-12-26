using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>A selected destination path in the pair, preserving its display spelling.</summary>
public sealed record HistoryPath(string Path, bool Folder)
{
    private readonly string key = PathNames.Key(Path ?? throw new System.Text.Json.JsonException());
    /// <summary>Matches the selected file or the folder and its descendants.</summary>
    public bool Matches(string destination) => Folder ? PathNames.IsSelfOrUnderKey(PathNames.Key(destination),key) : PathNames.Same(destination,Path);
}

namespace SyncShark.Cli.Shared;

public interface ILogFiles {
    TextWriter Open(string path, int bufferCharacters);
    string? Resolve(string folder, string pairId, string runId);
    /// <summary>Captures the byte boundary for a detached log read.</summary>
    long Length(string path);
    IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long start, long end, int bufferBytes, CancellationToken ct);
    void Prune(string folder, TimeSpan olderThan, DateTimeOffset now);
}

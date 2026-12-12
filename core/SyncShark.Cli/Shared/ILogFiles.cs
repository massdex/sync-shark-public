namespace SyncShark.Cli.Shared;

public interface ILogFiles {
    TextWriter Open(string path, int bufferCharacters);
    string? Resolve(string folder, string pairId, string runId);
    IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long start, long end, int bufferBytes, CancellationToken ct);
    void Prune(string folder, TimeSpan olderThan, DateTimeOffset now);
}

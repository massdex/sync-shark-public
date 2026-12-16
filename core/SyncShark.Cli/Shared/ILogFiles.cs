namespace SyncShark.Cli.Shared;

/// <summary>Opens log writers and reads captured byte ranges without locking out the writer.</summary>
public interface ILogFiles {
    /// <summary>Opens a log for append using the requested character buffer.</summary>
    TextWriter Open(string path, int bufferCharacters);
    /// <summary>Returns the exact log path for a pair and run, or null for invalid file names.</summary>
    string? Resolve(string folder, string pairId, string runId);
    /// <summary>Captures the byte boundary for a detached log read.</summary>
    long Length(string path);
    /// <summary>Reads records from start up to the exclusive byte boundary, distinguishing tears from malformed input.</summary>
    IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long start, long end, int bufferBytes, CancellationToken ct);
}

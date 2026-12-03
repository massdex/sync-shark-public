namespace Massdex.SyncShark.Desktop.Host;

/// <summary>The released command port, separate from optional richer fixture reads.</summary>
public interface IReleasedHost
{
    /// <summary>Run one exact command with separately supplied option values.</summary>
    Task<CommandReply> ExecuteAsync(ReleasedCommand command, IReadOnlyList<(string Flag, string Value)> options,
        Action<string>? line = null, CancellationToken cancellation = default);
}

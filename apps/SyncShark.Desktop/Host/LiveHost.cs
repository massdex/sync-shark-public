namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Delegates to the released CLI. Human-readable output is never a typed write target.</summary>
internal sealed class LiveHost(CliTransport transport) : IReleasedHost
{
    public Task<CommandReply> ExecuteAsync(ReleasedCommand command, IReadOnlyList<(string Flag, string Value)> options,
        Action<string>? line = null, CancellationToken cancellation = default)
    {
        var args = command.Spelling.Split(' ').ToList();
        foreach (var (flag, value) in options)
        {
            args.Add(flag);
            if (flag != "--show-files") args.Add(value);
        }
        return transport.RunAsync(args, line, cancellation);
    }
}

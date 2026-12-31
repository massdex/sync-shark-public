using SyncShark.Cli.Shared;
namespace SyncShark.Host;

internal sealed class DiagnosticLog(Host? host = null, string? id = null) : ILog
{
    // Providers are shared by account; the run log belongs to the calling pair.
    internal static readonly AsyncLocal<ILog?> PairLog = new();
    private ILog? Run => PairLog.Value ?? host?.CurrentLog(id!);
    public Exception? LastFailure => Run?.LastFailure;
    public void Line(string text) {
        if ((Run ?? LogFiles.App) is {} log) log.Line(text);
        else Console.Error.WriteLine(text);
    }
}

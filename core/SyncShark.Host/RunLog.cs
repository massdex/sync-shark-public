using SyncShark.Cli.Shared;
namespace SyncShark.Host;

public sealed class RunLog : ILog { public RunLog(ILogFiles files, string path, int bufferCharacters) => throw new NotImplementedException(); public void Line(string text) => throw new NotImplementedException(); public IDisposable Watch(Action<RunEvent, long> seen, out long start) => throw new NotImplementedException(); }

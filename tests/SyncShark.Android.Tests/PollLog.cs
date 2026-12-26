namespace SyncShark.Android.Tests;

/// <summary>Hands every log line to the test that waits for it.</summary>
internal sealed class PollLog(Action<string> receive) : ILog
{
    public void Line(string text) => receive(text);
}

using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>The two host signals, kept in one place so every fake service raises the same events.</summary>
internal sealed class FakeHostSignals
{
    internal event EventHandler? HostChanged;

    internal event EventHandler<LiveLinesEventArgs>? LiveLines;

    internal void RaiseChanged()
    {
        HostChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void RaiseLive(string runId, IReadOnlyList<RunLine> lines)
    {
        LiveLines?.Invoke(this, new LiveLinesEventArgs(runId, lines));
    }
}

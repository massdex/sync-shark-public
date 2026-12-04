using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One row of the operation-log table for a run's readable line.</summary>
public sealed class RunLineRowViewModel
{
    /// <summary>Wraps one host line.</summary>
    public RunLineRowViewModel(RunLine line)
    {
        Line = line;
    }

    /// <summary>The host's line.</summary>
    public RunLine Line { get; }

    /// <summary>The host's sequence number, used to keep the table ordered without a rebuild.</summary>
    public long Sequence => Line.Sequence;

    /// <summary>The sequence number text.</summary>
    public string SequenceText => Line.Sequence.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The readable line.</summary>
    public string Text => Line.Text;

    /// <summary>Whether this is a per-file effect line.</summary>
    public bool IsPerFile => Line.IsPerFile;

    /// <summary>The table's scope word.</summary>
    public string ScopeText => Line.IsPerFile ? DesktopText.Get("FileScope") : DesktopText.Get("LogScope");
}

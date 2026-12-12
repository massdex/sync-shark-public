using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>A projected run or file change and its displayed pair name.</summary>
internal sealed record ActivityEntry(RunLine Line, RunHistory Run, string Pair)
{
    internal (string,string,long) Key => (Line.Pair,Line.Log,Line.Sequence);
}

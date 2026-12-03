using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Additional structured state and synchronous commands supplied by the in-memory fixture.</summary>
public interface IStructuredHost
{
    /// <summary>Signals that a released command changed state displayed by the workspace.</summary>
    event Action? Changed;
    /// <summary>The configured pairs available for display or command targeting.</summary>
    IReadOnlyCollection<ReleasedPair> Pairs { get; }
    /// <summary>Validates and dispatches one command and preserves its delivery outcome.</summary>
    CommandReply Execute(string spelling, params (string Flag, string Value)[] options);
    /// <summary>Dispatch a command against the captured pair and its action-specific arguments.</summary>
    CommandReply ForPair(string spelling, string id, params (string Flag, string Value)[] options) =>
        Execute(spelling, new[] { ("--pair", id) }.Concat(options).ToArray());
}

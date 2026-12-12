using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>The selected history, independent of either client's controls and row templates.</summary>
public sealed record ActivityQuery(DateTime Since, DateTime Until, string Show, string Search, IReadOnlySet<string> Operations,
    IReadOnlySet<FileGroup> Types, HistoryPath? Path=null, int? Category=null, RunHistory? Span=null, long? SpanEnd=null);

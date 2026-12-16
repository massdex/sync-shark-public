using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Settled rows, their resumable bookmark and whether a lower candidate exists.</summary>
public sealed record ActivityPage(
    [property: JsonRequired] HistoryRow[] Rows,
    [property: JsonRequired] ActivityRequest Next,
    [property: JsonRequired] bool OlderAvailable);

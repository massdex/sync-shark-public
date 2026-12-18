using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The exact byte interval of one complete log record.</summary>
public readonly record struct HistoryKey(
    [property: JsonRequired] string Pair,
    [property: JsonRequired] string Log,
    [property: JsonRequired] long RecordStart,
    [property: JsonRequired] long RecordEnd);

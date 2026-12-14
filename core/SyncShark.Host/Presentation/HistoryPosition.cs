namespace SyncShark.Host.Presentation;

/// <summary>A saved resume point for one log: its byte boundaries and per-kind end markers.</summary>
public sealed record HistoryPosition(string Pair,string Log,long End,long Before,long Forward,Dictionary<string,DateTimeOffset>? Ended=null,Dictionary<string,DateTimeOffset>? LiveEnded=null,long? LiveBefore=null);

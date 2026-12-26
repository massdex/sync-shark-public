namespace SyncShark.Core.Contracts;

/// <summary>Durable journal identity and next position for one volume.</summary>
public sealed record JournalPosition(ulong JournalId, ulong NextUsn);

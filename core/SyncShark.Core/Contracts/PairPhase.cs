namespace SyncShark.Core.Contracts;

/// <summary>A pair loop's phase; its member names are the phase strings the status wire carries.</summary>
public enum PairPhase { Idle, Observing, Repairing, Acting, DiskFull }

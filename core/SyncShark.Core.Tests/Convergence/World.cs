namespace SyncShark.Core.Tests.Convergence;

public enum WorldKind { Single, Nested, IdenticalRoots }
public enum EndState { Converged, Failing, Stopped }
public sealed record Version(string Path, byte[] Bytes);
public sealed record CaseStep(string Operation, string Pair, string Path, string? Target, Version? Version, Fakes.Fault? Fault, bool Settle);
public sealed record ExpectedPair(string Pair, EndState State, IReadOnlyList<Version> Files, IReadOnlyList<string> Notices, IReadOnlyList<string> RepairOnly);
public sealed record CaseRow(string Id, WorldKind World, IReadOnlyList<CaseStep> Setup, IReadOnlyList<CaseStep> Steps, IReadOnlyList<ExpectedPair> Expected);
public sealed class World { public World(WorldKind kind, int seed) => throw new NotImplementedException(); public Task RunAsync(CaseRow row, CancellationToken ct) => throw new NotImplementedException(); }

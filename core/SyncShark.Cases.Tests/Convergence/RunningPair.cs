using SyncShark.Core.Loop;
using SyncShark.Cases.Tests.Fakes;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>One pair of a running case: its definition, account, loop and the versions its user is owed.</summary>
internal sealed record RunningPair(PairDef Def, string Root, FakeDropbox Account, PairLoop Loop, CaseLog Log, VersionLedger Ledger);

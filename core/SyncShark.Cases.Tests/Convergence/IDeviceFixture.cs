using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>What a platform supplies to the shared convergence driver: its local files, its observer, the user's native changes,
/// snapshots and bin, all stamped by the driver's one clock. Members with a body serve only steps <see cref="WindowsOnly"/> tags.</summary>
public interface IDeviceFixture : IDisposable
{
    /// <summary>The disposable folder this world's files live under.</summary>
    string Root { get; }

    /// <summary>The native path of a path relative to <see cref="Root"/>.</summary>
    string At(string relative);

    /// <summary>The platform's local effects port, as the engine uses it.</summary>
    ILocalFiles Files { get; }

    /// <summary>The platform's change observer, recording into <paramref name="observed"/>.</summary>
    ILocalObserver Observe(IObservedStore observed, ILog log);

    /// <summary>Creates a setup entry under <paramref name="root"/> as the user would.</summary>
    void Seed(string root, TreeEntry entry);

    /// <summary>Makes one user change under <paramref name="root"/>.</summary>
    void Apply(string root, Stimulus change);

    /// <summary>Swaps a fixture root using the same native move and creation as ordinary user changes.</summary>
    void ChangeRoot(string root, Stimulus change) {
        bool restore = change.Operation == StimulusKind.RestoreRoot;
        var saved = root + "-original";
        Apply("", change with { Operation = StimulusKind.Move, Path = root, Target = restore ? root + "-replacement" : saved });
        Apply("", restore ? change with { Operation = StimulusKind.Move, Path = saved, Target = root }
            : change with { Operation = StimulusKind.CreateFolder, Path = root });
    }

    /// <summary>Reads the tree under <paramref name="root"/>; <paramref name="inFlight"/> skips engine stages and items that vanish while read.</summary>
    IEnumerable<TreeEntry> Local(string root, bool inFlight = false);

    /// <summary>The platform file identity the engine records for the item at a native path.</summary>
    long FileId(string path);

    /// <summary>Content IDs of every version the platform bin holds for this world.</summary>
    IEnumerable<string> RecoveredVersions();

    /// <summary>Original fixture-relative paths where the bin retains them; private bins without path metadata report only content.</summary>
    IEnumerable<(string? Path, string Digest)> RecoveredFiles() => RecoveredVersions().Select(id => ((string?)null, id));

    /// <summary>Creates the online-only pair loop with the platform's registration callbacks.</summary>
    PairLoop OnlineLoop(PairDef pair, Db db, ILocalObserver observer, Fakes.FakeDropbox account, ILog log) => throw new NotSupportedException(nameof(OnlineLoop));

    /// <summary>Disconnects the native registration before a session closes, if it has one.</summary>
    void Disconnect() { }

    /// <summary>Refuses new names in a native folder until <see cref="Unblock"/>, so the engine's next install there fails.</summary>
    void DenyAddFile(string folder);

    /// <summary>Lifts a <see cref="DenyAddFile"/> or <see cref="Block"/>.</summary>
    void Unblock(string path);

    /// <summary>Whether this machine can run the row; prints why not.</summary>
    bool CanRun(CaseRow row) => true;

    /// <summary>Makes the next named operation on a native path fail with a local fault.</summary>
    void Block(string path, Fakes.Fault fault) => throw new NotSupportedException(nameof(Block));

    /// <summary>Creates a directory junction at <paramref name="path"/> to <paramref name="target"/>.</summary>
    void Junction(string root, string path, string target) => throw new NotSupportedException(nameof(Junction));

    /// <summary>Runs and checks the bin trim on a disposable volume.</summary>
    Task Trim(TrimBin step, CancellationToken ct) => throw new NotSupportedException(nameof(Trim));

    /// <summary>Pins or frees the online-only file at <paramref name="path"/> through the loop.</summary>
    void Pin(PairLoop loop, string path, bool pinned) => throw new NotSupportedException(nameof(Pin));

    /// <summary>Runs Host's first-sync command for the stopped pair against the database file.</summary>
    Task Reset(PairDef pair, Fakes.FakeDropbox account, string database, CancellationToken ct) => throw new NotSupportedException(nameof(Reset));

    /// <summary>Null when the file at a native path is online-only exactly when <paramref name="cold"/>; otherwise what the platform reports.</summary>
    string? Residency(string path, bool cold) => throw new NotSupportedException(nameof(Residency));
}

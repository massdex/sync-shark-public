using System.Reflection;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder is deleted or moved on one side and the other side refuses to do that with the whole folder: afterwards both sides hold the same, and no empty folder has come back.</summary>
internal static class RefusedFolderCheck
{
    private static readonly string[] Synced = ["old/a", "old/b", "old/sub/c", "old/empty/", "keep"];

    public static Task Run() => Check.All([..
        from size in new[] { 2, 4 }
        from move in new[] { false, true }
        from refusal in new[] { nameof(TextKey.FailDropboxTooManyFiles), nameof(TextKey.FailDropboxNoPermission), nameof(TextKey.FailLocalInUse) }
        let name = $"{(move ? "move" : "deletion")}, {refusal}, turns of {size}"
        select new Check(name, () => Refused(name, size, move, refusal))]);

    // Dropbox refuses a folder with too many files each time and goes on refusing; any other refusal ends before the next try.
    private static async Task Refused(string name, int size, bool move, string refusal)
    {
        await using var f = await SyncedPair.Synced(Synced);
        f.TurnSize = size;
        var writer = DispatchProxy.Create<IRemoteWriter, Account>(); var account = (Account)(object)writer;
        account.Cloud = f.cloud; f.Writer = writer;
        var onPc = refusal != nameof(TextKey.FailLocalInUse);
        if (onPc) account.Refusal = refusal;
        await f.Journal(async observed =>
        {
            using (var open = onPc ? null : new FileStream(f.At("old/a"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (!onPc) { if (move) f.cloud.User.Move("/Parent/old", "/Parent/new"); else f.cloud.User.Delete("/Parent/old"); await f.ObserveDropbox(); }
                await observed();
                await f.Turns();
                Check.Require(onPc ? account.Refused > 0 : File.Exists(f.At("old/a")), "Nothing was refused: " + string.Join(", ", f.sent));
            }
            if (refusal != nameof(TextKey.FailDropboxTooManyFiles)) account.Refusal = null;
            for (var sent = -1; sent != f.sent.Count;) { sent = f.sent.Count; await observed(); await MovedAcrossPagesCheck.Retried(f); }
        }, () =>
        {
            // Done before the journal is read: a read halfway through a deletion makes the files due before their folder.
            if (!onPc) return;
            if (move) Directory.Move(f.At("old"), f.At("new")); else Directory.Delete(f.At("old"), true);
        });
        var story = $"{account.Refused} refusals by Dropbox, done [{string.Join(", ", f.sent)}]";
        Console.WriteLine($"{name}: {story}");
        TreeEntry[] expected = [new("keep", [1]), .. move ? new TreeEntry[] { new("new", null), new("new/a", [1]), new("new/b", [1]), new("new/sub", null), new("new/sub/c", [1]), new("new/empty", null) } : []];
        TreeCompare.Equal(expected, PcUser.Local(f.pair.LocalRoot), "PC, " + story);
        TreeCompare.Equal(expected, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox, " + story);
    }

    /// <summary>The account; it refuses to delete or move a folder that holds a file.</summary>
    public class Account : DispatchProxy
    {
        internal FakeDropbox Cloud = null!;
        internal string? Refusal;
        internal int Refused;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => args switch
        {
            [IReadOnlyList<DeleteItem> items, CancellationToken ct] when Refusal != null => Each(items, i => i.RemotePath, i => FakeDropbox.Stopped(i, ct), i => Cloud.DeleteAsync([i], ct)),
            [IReadOnlyList<MoveItem> items, CancellationToken ct] when Refusal != null => Each(items, i => i.FromPath, _ => Task.FromResult<WriteResult?>(null), i => Cloud.MoveAsync([i], ct)),
            _ => method!.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null)
        };
        private async Task<IReadOnlyList<WriteResult>> Each<T>(IReadOnlyList<T> items, Func<T, string> path, Func<T, Task<WriteResult?>> stopped, Func<T, Task<IReadOnlyList<WriteResult>>> send)
        {
            var answers = new List<WriteResult>();
            foreach (var item in items)
            {
                if (await Cloud.ReadOneAsync(path(item), default) is not { Facts.IsFolder: true } folder || Cloud.Snapshot(folder.Path).Entries.All(e => e.Facts!.IsFolder)) { answers.AddRange(await send(item)); continue; }
                if (await stopped(item) is { } no) { answers.Add(no); continue; }
                Refused++; answers.Add(new(Outcome.Permanent, null, Refusal, null));
            }
            return answers;
        }
    }
}

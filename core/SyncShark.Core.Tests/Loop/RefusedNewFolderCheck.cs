using System.Reflection;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Dropbox refuses to make a new folder of the PC. When it refuses the name, what is in the folder fails with a notice of its own and is tried again on
/// the schedule of a failure; any other refusal can pass, and the content waits for its folder.</summary>
internal static class RefusedNewFolderCheck
{
    public static Task Run() => Check.All([.. from refusal in new[] { nameof(TextKey.FailDropboxNameRejected), nameof(TextKey.FailDropboxNoPermission) }
        select new Check(refusal, () => Refused(refusal))]);

    private static async Task Refused(string refusal)
    {
        var name = refusal == nameof(TextKey.FailDropboxNameRejected);
        await using var f = await SyncedPair.Synced("beside");
        // What is due is read by a clock that stands before every next try, so only a press makes an item due again.
        await f.db.DisposeAsync(); f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default, new FakeTimeProvider());
        var writer = DispatchProxy.Create<IRemoteWriter, Account>(); var account = (Account)(object)writer;
        account.Cloud = f.cloud; account.Refusal = refusal; f.Writer = writer;
        Directory.CreateDirectory(f.At("new/sub"));
        string[] items = ["new", "new/sub", "new/f", "new/sub/g"];
        foreach (var file in items[2..]) File.WriteAllBytes(f.At(file), [5]);
        await f.Observe([.. items.Select(f.Seen)]);
        string Rows() => $"{account.Asked} requests: " + string.Join("; ", items.Select(i => $"{i} {f.Row(i)!.LastError} after {f.Row(i)!.Tries}"));
        void Require(int asked) => Check.Require(account.Asked == asked && f.Row("new")!.LastError == refusal &&
            items[1..].All(i => f.Row(i) is { Base: null } row && row.LastError == (name ? refusal : null) && row.Tries > 0 == name), Rows());
        await f.Turns();
        Require(1);
        await f.RequireSent([]);
        // The content comes due without its folder: the folder is asked for once more, whatever the number of items in it.
        foreach (var item in items[1..]) Check.Require((await f.db.Pairs.RetryAsync(f.pair.Id, item, default)).Found, "The Retry did not find " + item);
        await f.Turns();
        Require(2);
        await f.RequireSent([]);
        account.Refusal = null;
        await f.Reopen(); // With the ordinary clock, by which the next tries come.
        await f.Settled();
        foreach (var item in items) Check.Require(await f.InDropbox(item) != null && f.Row(item) is { Base: not null, LastError: null }, "Afterwards: " + Rows());
    }

    /// <summary>The account; it refuses to make the folder "new", and nothing below that is ever asked for meanwhile.</summary>
    public class Account : DispatchProxy
    {
        internal FakeDropbox Cloud = null!;
        internal string? Refusal;
        internal int Asked;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (Refusal != null && method!.Name is nameof(IRemoteWriter.CreateFoldersAsync) or nameof(IRemoteWriter.UploadAsync))
            {
                Check.Require(args![0] is IReadOnlyList<string> and ["/Parent/new"], $"{method!.Name} was asked for something in the refused folder");
                Asked++;
                return Task.FromResult<IReadOnlyList<WriteResult>>([new(Outcome.Permanent, null, Refusal, null)]);
            }
            return method!.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}

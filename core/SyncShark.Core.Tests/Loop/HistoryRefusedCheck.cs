using System.Net;
using System.Reflection;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A first sync with Respect deletes asks Dropbox for the history of a deleted name that only the PC still has. A history that Dropbox refuses for good
/// makes the file new; any other failure waits and is asked again.</summary>
internal static class HistoryRefusedCheck
{
    private static readonly Exception[] Passing =
    [
        new HttpRequestException("The connection dropped"), new System.Text.Json.JsonException("The answer broke off"),
        new RefusedReadException("slow down", null, HttpStatusCode.TooManyRequests, new(Outcome.Transient, null, nameof(TextKey.WaitTooManyRequests), TimeSpan.FromSeconds(1))),
        // A refused sign-in is an answer about the account, not about the history.
        new RefusedReadException("signed out", null, HttpStatusCode.Unauthorized, new(Outcome.Permanent, null, nameof(TextKey.DropboxRefused), null)),
    ];

    public static Task Run() => Check.All([
        .. from reason in new[] { "not_file", "restricted_content" } select new Check(reason, () => RefusedForGood(reason)),
        .. from error in Passing select new Check(error.Message, () => AskedAgain(error))]);

    private static async Task RefusedForGood(string reason)
    {
        using var http = new HttpClient(new ReplyWire((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
            { Content = new StringContent($$$$"""{"error_summary":"path/{{{{reason}}}}/","error":{".tag":"path","path":{".tag":"{{{{reason}}}}"}}}""") })));
        var f = await DeletedName(Provider(http).LastDeletionAsync);
        await using var pair = f;
        await f.Settled();
        await f.RequireSent(["Upload f"], "f");
        Check.Require(f.Row("f") is { Base: not null, LastError: nameof(TextKey.InfoHistoryUnread) }, $"The file is {f.Row("f")}");
    }

    private static async Task AskedAgain(Exception error)
    {
        var asked = 0; var answers = false;
        var f = await DeletedName((_, _) => { asked++; return answers ? Task.FromResult<DeletionRecord?>(null) : throw error; });
        await using var pair = f;
        await f.Turns();
        await f.RequireSent([]);
        Check.Require(asked > 0 && f.Row("f") is { Base: null, LastError: null }, $"Asked {asked} times, the file is {f.Row("f")}");
        var failed = asked; answers = true; // Dropbox answers: it has no history of the name.
        await f.Settled();
        Check.Require(asked > failed, "Dropbox was not asked again");
        await f.RequireSent(["Upload f"], "f");
        Check.Require(f.Row("f") is { Base: not null, LastError: null }, $"Afterwards the file is {f.Row("f")}");
    }

    private static async Task<SyncedPair> DeletedName(Func<string, CancellationToken, Task<DeletionRecord?>> history)
    {
        var f = await SyncedPair.Synced("beside");
        var reader = DispatchProxy.Create<IRemoteReader, Account>(); var account = (Account)(object)reader;
        account.Cloud = f.cloud; account.History = history; f.Reader = reader;
        await f.Range(FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes);
        await f.db.Pairs.BeginFirstSyncAsync(f.pair.Id, "", default);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("f", new(false, "id:gone", "rev", "hash", 1, 1))], null, default);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("f", null)], null, default);
        File.WriteAllBytes(f.At("f"), [5]);
        await f.Observe(f.Seen("f"));
        return f;
    }

    /// <summary>The account, whose answer about a deleted name is the check's.</summary>
    public class Account : DispatchProxy
    {
        internal IRemoteReader Cloud = null!;
        internal Func<string, CancellationToken, Task<DeletionRecord?>> History = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name == nameof(IRemoteReader.LastDeletionAsync)
            ? History((string)args![0]!, (CancellationToken)args[1]!) : method.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
    }
}

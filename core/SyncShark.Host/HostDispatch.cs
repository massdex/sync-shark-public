using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;

namespace SyncShark.Host;

internal sealed class HostDispatch(Host host)
{
    internal readonly string instance = ResourceNames.NewId();
    // Catalog keys whose request type has another name.
    internal const string HostGet = nameof(HostGet), PairList = nameof(PairList),
        PairGet = nameof(PairGet), PairSetPaused = nameof(PairSetPaused),
        PairSetExclusion = nameof(PairSetExclusion), PairAcceptRoots = nameof(PairAcceptRoots),
        ItemChooseDevice = nameof(ItemChooseDevice), ItemChooseDropbox = nameof(ItemChooseDropbox),
        ItemRetry = nameof(ItemRetry), ItemSetIgnored = nameof(ItemSetIgnored),
        ItemPin = nameof(ItemPin), ItemDeleteRefusedVersion = nameof(ItemDeleteRefusedVersion), ItemUseThisVersion = nameof(ItemUseThisVersion),
        HostSetSettings = nameof(HostSetSettings), AccountConnect = nameof(AccountConnect),
        AccountDisconnect = nameof(AccountDisconnect), PairRemove = nameof(PairRemove),
        PairAdd = nameof(PairAdd), PairRepair = nameof(PairRepair),
        PairCancelRepair = nameof(PairCancelRepair);
    private readonly Dictionary<string, (string Key, bool Act, Func<JsonElement,Action<object>,Func<object?,Task>,CancellationToken,Task<ApiResult>> Handle)> routes = new(StringComparer.Ordinal);
    private readonly Dictionary<string,JsonElement> rows = Catalog();
    internal string[] Methods => routes.Keys.ToArray();
    internal string? Key(string method) => routes.TryGetValue(method, out var route) ? route.Key : null;
    internal void CheckCatalog() {
        if (rows.Count != 0) throw new InvalidDataException(string.Join(",",rows.Keys));
    }
    internal void Bind<T>(string key, Func<T,CancellationToken,Task<ApiResult>> handler) where T : class {
        BindProgress<T>(key,(p,_,ct) => handler(p,ct));
    }
    internal void BindProgress<T>(string key,Func<T,Func<object?,Task>,CancellationToken,Task<ApiResult>> handler,
        Func<JsonElement,ApiResult>? selectedFolder=null, Func<string,ItemList,CancellationToken,Task<ApiResult>>? noticeBatch=null) where T : class {
        if (!rows.Remove(key, out var row)) throw new InvalidDataException(key);
        var act = CliCatalogResource.ChangesState(row.GetProperty("kind").GetString());
        var method = row.GetProperty("method").GetString()!;
        routes.Add(method,(key,act,async (body,bound,progress,ct) => {
            // PC picker actions use an absolute parent, not an account. Decode the whole variant strictly;
            // the picker refreshes its own listing, and no host account or pair setting has changed.
            if(selectedFolder!=null && body.ValueKind==JsonValueKind.Object && body.TryGetProperty(CreateLocalFolder.ParentField,out _)) {
                bound(key == nameof(ItemMove) ? nameof(RenameLocalFolder) : nameof(CreateLocalFolder));
                try { return selectedFolder(body); }
                catch(Exception e) when(LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { return new ApiResult(ApiResult.Failed,Reason:LogFiles.Report(key,e)); }
            }
            T? input = null;
            ApiResult result;
            if (noticeBatch != null && body.ValueKind == JsonValueKind.Object && body.TryGetProperty(ApiWire.Json.PropertyNamingPolicy!.ConvertName(nameof(ItemList.View)), out _))
            {
                var page = ApiWire.Input<ItemList>(body);
                bound(page);
                result = await noticeBatch(method,page,ct);
            }
            else {
                input = ApiWire.Input<T>(body);
                bound(input);
                result = await handler(input,progress,ct);
            }
            // A preview changes nothing, so it does not make watchers reload.
            if (ApiWire.IsAction(act,input) && result.Status is ApiResult.Ok or ApiResult.Partial) host.Changes.Changed();
            return result;
        }));
    }
    private static Dictionary<string,JsonElement> Catalog() {
        using var doc = EmbeddedJson.Load(typeof(Text).Assembly, ResourceNames.Cli);
        var rows = doc.RootElement.GetProperty("operations").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x.Clone());
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var commandsInCatalog = doc.RootElement.GetProperty("commands").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ToHashSet();
        foreach (var row in rows.Values) foreach (var alias in row.GetProperty("cli").EnumerateArray())
            if (alias.GetString() is not {} key || !commandsInCatalog.Contains(key) || !aliases.Add(key)) throw new InvalidDataException(nameof(aliases));
        return rows;
    }
    internal async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default,Func<JsonElement,Task>? progress = null) {
        var frame = ApiWire.CallFrame(method,input,instance);
        var pages = ListingPages.For(input,progress != null);
        var whole = true;
        Func<object?,Task>? outputs = progress != null ? output => progress(JsonSerializer.SerializeToElement(output,ApiWire.Json))
            : pages != null ? output => {
                whole &= pages.Add(JsonSerializer.SerializeToUtf8Bytes(output,ApiWire.Json));
                return Task.CompletedTask;
            } : null;
        // Host work, such as building an account's provider, may block; an app's UI thread gets the task back at once. A cancelled call never dispatches.
        var result = await Task.Run(() => Call(frame,ct,outputs),ct).ConfigureAwait(false);
        var reply = JsonSerializer.Deserialize<ApiResult>(ApiWire.ResultFrame(result).AsSpan(1),ApiExchange.Reply)!;
        return pages == null ? reply : whole && pages.Join(reply) is {} joined ? joined : new(ApiResult.Unknown);
    }
    // One function: one call has one terminal log line, which needs the operation, the input, the reply and a failed delivery of the same call.
    internal async Task<ApiResult> Call(byte[] frame,CancellationToken ct,Func<object?,Task>? progress = null) {
        string key = nameof(ApiCall);
        bool act = true;
        Exception? delivery = null;
        object? input = null;
        ApiResult? result = null;
        try { return result = await Dispatch(); }
        finally {
            if (act && !(result?.IsOk() == true && (input is ItemList || result.Value is NoticeActionResult)) &&
                !(input is IFileSelection && result?.Status is ApiResult.Ok or ApiResult.Partial))
                Terminal(key,input,delivery != null ? new(ApiResult.Unknown) : result ?? new(ct.IsCancellationRequested ? ApiResult.Cancelled : ApiResult.Unknown));
        }
        async Task Output(object? value) {
            if (value is ItemOutcome item) LogFiles.Result(key,item.Status,input is ItemUpload ? item.Destination ?? "" : item.Path,input is ItemMove {Copy:true} ? OptionKeys.CopyFile : "");
            if (progress == null) return;
            try { await progress(value); }
            catch (Exception error) {
                delivery = error;
                progress = null;
                throw;
            }
        }
        async Task<ApiResult> Dispatch() {
            try {
                if (frame.Length - sizeof(byte) > PipeFrame.MaximumPayload) return new(ApiResult.Invalid);
                using var doc = JsonDocument.Parse(frame.AsMemory(1),new JsonDocumentOptions { AllowDuplicateProperties = false });
                var call = ApiWire.Input<ApiCall>(doc.RootElement);
                if (!routes.TryGetValue(call.Method,out var route)) return new(ApiResult.Unsupported);
                key = route.Key;
                // Rejection can precede typed binding; a stale preview still isn't an action.
                act = route.Act && !(call.Params.ValueKind == JsonValueKind.Object &&
                    call.Params.TryGetProperty(ApiWire.Json.PropertyNamingPolicy!.ConvertName(nameof(ItemRename.Preview)),out var preview) && preview.ValueKind == JsonValueKind.True);
                if (call.Version != ApiWire.Version) return new(ApiResult.Unsupported);
                if (call.Instance != instance && (route.Key != HostGet || call.Instance != null)) return new(ApiResult.Stale);
                if (route.Key is not (HostGet or CommandKeys.HostStop or CommandKeys.HostWatch) && host.StartupState != HostInfo.Ready) return new(ApiResult.NotReady,Reason:host.Refusal);
                return await route.Handle(call.Params,value => input=value,Output,ct);
            } catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { return Failed(e); }
        }
    }
    /// <summary>The result a failed request replies.</summary>
    internal static ApiResult Failed(Exception error) => error switch {
        KeyNotFoundException => Worded(ApiResult.Absent,error),
        ItemFailedException { Cause: TextKey.RequestFailed } => new(ApiResult.Unknown),
        ItemFailedException => Worded(ApiResult.Failed,error),
        InsufficientSpaceException => new(ApiResult.Failed,Reason:error.Message,Refusal:TextKey.FailLocalNoSpace),
        InvalidDataException => Worded(ApiResult.Refused,error),
        ArgumentException => Worded(ApiResult.Invalid,error),
        JsonException or FormatException => new(ApiResult.Invalid),
        _ => new(ApiResult.Failed,Reason:RunLog.FailureTag(error),Refusal:Sentence(error) ?? TextKey.RequestFailed)
    };
    // Our own sentence goes to the client; any other text stays in the log.
    private static ApiResult Worded(string status,Exception error) {
        var key = Sentence(error) ?? (Text.Of(error) == error.Message ? null : TextKey.RequestFailed);
        if (key == TextKey.RequestFailed && error.Message != ApiResult.Stale || error.InnerException != null || error is ItemFailedException)
            LogLine.Result(LogFiles.App, nameof(HostDispatch), error.GetType().Name, error:error);
        // Both apps read the stale code of a Save in Reason and list the folders again; the user reads Refusal.
        return new(status,Reason:key == TextKey.RequestFailed && error.Message != ApiResult.Stale ? Text.Get(TextKey.RequestFailed) : error.Message,Refusal:key);
    }
    /// <summary>The key of a failure whose text is one whole sentence of ours, so that every client can show it.</summary>
    internal static TextKey? Sentence(Exception error) => Text.All.Where(t => t.Value == error.Message).Select(t => (TextKey?)t.Key).FirstOrDefault();
    private static void Terminal(string key,object? input,ApiResult reply) {
        var refused = reply.Status == ApiResult.Refused ? input as SetExclusion : null;
        string variant = input switch {
            string local => local, DriveSet d => d.Preference == null ? CommandKeys.DrivesDisable : CommandKeys.DrivesEnable,
            ItemMove {Copy:true} => OptionKeys.CopyFile, SetPaused p => p.Paused ? CommandKeys.Pause : CommandKeys.Resume,
            SetIgnored i => i.Mute ? NoticeOffer.Mute : i.Ignored ? NoticeOffer.Ignore : NoticeOffer.Restore, Pin p => p.Pinned ? CommandKeys.KeepOnThisPc : CommandKeys.MakeOnlineOnly,
            ItemRename or SetExclusion => OptionKeys.Confirm, AcceptRoots r when r.ValidChoice() => r.Choice,
            RemovePair {Choice: OptionKeys.DownloadValue or OptionKeys.NowValue or OptionKeys.CancelValue} r => r.Choice,
            AddPair { FirstSync: OptionKeys.PcValue or OptionKeys.DropboxValue or OptionKeys.NewestValue } a => a.FirstSync,
            PairUpdate p => p.Name != null ? nameof(p.Name) : p.DropboxIcon != null ? nameof(p.DropboxIcon) : p.FixWindowsNames != null ? nameof(p.FixWindowsNames) :
                p.NewFilesOnlineOnly != null ? nameof(p.NewFilesOnlineOnly) : p.IgnoreRuleDelta != null ? nameof(p.IgnoreRuleDelta) : nameof(p.Ignores),
            // Only a name of our own catalogue; any other is text the caller typed.
            DropboxCall c when Routes.Admits(c.Route) => c.Route,
            _ => ""
        };
        var (pair,path) = input switch { ItemPath i => (i.Pair,i.Path), SetIgnored i => (i.Pair,i.Path), Pin i => (i.Pair,i.Path),
            DeleteRefusedVersion i => (i.Pair,i.Path), _ => ("","") };
        if (reply.Status is ApiResult.Invalid or ApiResult.NotReady or ApiResult.Unsupported || !Guid.TryParseExact(pair,ResourceNames.IdFormat,out _)) (pair,path)=("","");
        else path = LogPath(path, input switch { ItemPath i => i.Notice, SetIgnored i => i.Notice, _ => null }, input is SetIgnored { Mute:true });
        var reason = reply.Reason == ApiResult.Stale ? ApiResult.Stale : reply.Refusal?.ToString();
        if (refused != null) {
            variant += LogLine.FactSeparator + LogLine.CountFact + CommandText.Count(refused.Rows.Count);
            reason ??= reply.Reason;
        }
        LogFiles.Result(key,reply.Status,path,string.Join(refused == null ? " " : LogLine.FactSeparator, new[]{variant,pair,reason}.Where(v=>!string.IsNullOrEmpty(v))));
        if (refused == null) return;
        foreach (var row in refused.Rows)
            LogFiles.Result(key, LogLine.NotChanged, row == null ? "" : LogPath(row.Path, row.Notice), refused.Id);
    }
    private static string LogPath(string path, string? notice, bool mute = false) {
        try { return HostApi.NoticePath(path, notice, mute); }
        catch (ArgumentException) { return ""; }
    }
}

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>The pair list's own actions, and the page and hosts the other pair editor tests share.</summary>
public sealed class PairsViewModelTests
{
    internal static PairsViewModel Page(Massdex.SyncShark.Desktop.Host.IStructuredHost host,RecordingDialogService dialogs) { var external=new RecordingExternalActions(); return new(host,dialogs,external,new(host,external)); }

    internal static (global::SyncShark.Core.Contracts.PairDef, SelectionHost, PairsViewModel) SelectionPage()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account").Definition;
        var host = new SelectionHost(pair, "ok", "ok");
        return (pair, host, Page(host, new RecordingDialogService()));
    }

    /// <summary>Clicks a folder's tick box in the open pair's tree, as a user does; an unticked or mixed box becomes ticked.</summary>
    internal static async Task Click(PairsViewModel page,string side,string path) {
        await page.LoadExclusions(); var pair=page.Selected!.Definition;
        await new FolderNode(page,pair,side,FolderSelection.Child(side,side=="local" ? pair.LocalRoot : pair.RemoteRoot,path),path,true).Toggle.ExecuteAsync();
    }

    [Fact]
    public async Task Card_switch_pauses_another_pair_without_resolving_the_open_draft()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("one","One",@"C:\one","/one","account"), TestHost.Pair("two","Two",@"C:\two","/two","account")]);
        var page = Page(host,new RecordingDialogService());
        page.SelectPair("one"); page.Draft = IgnoreRule.Parse("FileName:pending.txt");
        await page.TogglePause.ExecuteAsync(page.Pairs.Single(r => r.Facts.Definition.Id == "two").Facts);
        Assert.True(host.Pairs.Single(p => p.Definition.Id == "two").Definition.Rules.Paused);
        Assert.Equal("one", page.Selected!.Definition.Id); Assert.Equal(IgnoreRule.Parse("FileName:pending.txt"), page.Draft);
    }

    [Fact]
    public async Task Card_switch_pauses_and_resumes_through_the_shared_pause_state()
    {
        var host = new RecordingHost(new([TestHost.Pair("one","One",@"C:\one","/one","account")])); var page = Page(host,new RecordingDialogService());
        var row = page.Pairs.Single(); var id = row.Facts.Definition.Id;
        Assert.True(row.IsSyncing); Assert.Equal(ClientText.Get(ClientKey.PairSyncingTip), row.SwitchTip);
        await page.TogglePause.ExecuteAsync(row.Facts); page.Refresh();
        var paused = host.Pairs.Single(p => p.Definition.Id == id);
        Assert.True(paused.Definition.Rules.Paused); Assert.Null(paused.Definition.Rules.ResumeAt);
        var status = new StatusRead(new("ok"), new HostInfo("sample", ApiWire.Version, [], "ready", null, 0), host.Pairs.ToArray());
        Assert.Equal(TrayState.Paused, Massdex.SyncShark.Desktop.Services.TrayStateMapper.Map(status, false, [paused]));
        Assert.False(row.IsSyncing); Assert.Equal(ClientText.Get(ClientKey.PairPausedTip), row.SwitchTip);
        await page.TogglePause.ExecuteAsync(row.Facts); page.Refresh();
        Assert.False(host.Pairs.Single(p => p.Definition.Id == id).Definition.Rules.Paused); Assert.True(row.IsSyncing);
        // The switch pauses until it is used again: neither request names a time.
        Assert.Equal([new SetPaused(true, id), new SetPaused(false, id)], host.Sent.OfType<SetPaused>());
    }

    [Fact]
    public async Task A_refused_reset_keeps_the_chosen_first_sync_choices_until_one_is_accepted()
    {
        var shown = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account"); var roots = new global::SyncShark.Core.Contracts.RootIds(1, "2", "id:p", "3");
        var host = new ReleasedCommandHost([shown with { Definition = shown.Definition with { Roots = roots } }]); var sent = new RecordingHost(host); var dialogs = new RecordingDialogService(); var page = Page(sent,dialogs);
        const string id = "p"; page.SelectPair(id);
        var choices = page.EditorChoices; choices.Differs = choices.DiffersOptions.Last(); choices.OneSide = choices.OneSideOptions.First(o => o != choices.OneSide);
        var reset = new AcceptRoots(id, "first-sync", choices.DiffersValue, choices.OneSide.Value, ExpectedRoots: roots);
        host.StartupRefusal = "The host is unavailable."; await page.ResetRoots.ExecuteAsync(page.Selected); host.StartupRefusal = null;
        Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.Same(choices, page.EditorChoices);
        await page.ResetRoots.ExecuteAsync(page.Selected);
        Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.NotSame(choices, page.EditorChoices);
        await page.KeepRoots.ExecuteAsync(page.Selected); Assert.Null(dialogs.Confirmations.Last().Choices);
        Assert.Equal([reset, reset, new AcceptRoots(id, "keep", ExpectedRoots: roots)], sent.Sent.OfType<AcceptRoots>());
    }

    [Fact]
    public void A_refused_storage_choice_shows_on_its_own_row_and_keeps_the_saved_value()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); page.SelectPair(host.Pairs.First().Definition.Id);
        Assert.False(page.NewFilesOnlineOnly.Value); var error = page.ErrorMessage; host.StartupRefusal = "The host is unavailable.";
        page.NewFilesOnlineOnly.Value = true;
        Assert.False(page.NewFilesOnlineOnly.Value); Assert.Contains(host.StartupRefusal, page.NewFilesOnlineOnly.ErrorMessage); Assert.Equal(error, page.ErrorMessage);
        host.StartupRefusal = null; page.NewFilesOnlineOnly.Value = true;
        Assert.True(page.NewFilesOnlineOnly.Value); Assert.False(page.NewFilesOnlineOnly.HasError);
    }

    // Forwards to the fake host and records every request; for a pair update, Reply replaces the host's answer and Hold delays it.
    internal sealed class RecordingHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public List<object?> Sent { get; } = [];
        /// <summary>The method of each request in <see cref="Sent"/>.</summary>
        public List<string> Methods { get; } = [];
        public Task? Hold { get; set; }
        public ApiResult? Reply { get; set; }
        /// <summary>Every streamed read, such as a folder listing or a search.</summary>
        public List<object?> Streamed { get; } = [];
        /// <summary>Answers a folder listing instead of the host when it returns a result.</summary>
        public Func<FolderChildren,ApiResult?>? Listing { get; set; }
        public override Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) {
            Streamed.Add(input);
            return input is FolderChildren read && Listing?.Invoke(read) is {} reply ? Task.FromResult(reply) : Host.StreamAsync(method,input,output,ct);
        }
        public override async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            Sent.Add(input); Methods.Add(method); if (input is not PairUpdate) return await Host.Call(method,input,ct);
            var reply = Reply ?? await Host.Call(method,input,ct);
            if (Hold != null) await Hold;
            return reply;
        }
    }

    internal sealed class SelectionHost(global::SyncShark.Core.Contracts.PairDef pair,string local,string remote) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        /// <summary>Splits a synthetic listing between a progress page and its terminal rows.</summary>
        public async Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) {
            var reply=await Call(method,input,ct);
            if(reply.Value is not FolderChild[] {Length:>1} rows) return reply;
            await output(System.Text.Json.JsonSerializer.SerializeToElement(rows[..^1],ApiWire.Json));
            return reply with {Value=rows[^1..]};
        }
        public ApiResult? SaveReply { get; init; }
        public string? Created;
        public int CreateCount {get;private set;}
        public Func<Task<ApiResult>>? ChildReply;
        public List<PairUpdate> Updates {get;}=[];
        public List<FolderChildren> Reads {get;}=[];
        public List<SetExclusion> Batches {get;}=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs {get;}=[new(pair,false,null,null,null)];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(input is CreateLocalFolder pc) { CreateCount++; Created=pc.Name; return Task.FromResult(new ApiResult(ApiResult.Ok,new CreatedLocalFolder(1,0,0,0))); }
            if(input is CreateFolder create) { CreateCount++; Created=create.ChildName; return Task.FromResult(new ApiResult(ApiResult.Ok)); }
            if(input is ItemStat stat) return Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata(stat.Path!,"id:fixture",null,true,null,null,null)));
            if(input is SetExclusion batch) { Batches.Add(batch); if(!batch.Preview && SaveReply!=null) return Task.FromResult(SaveReply); return Task.FromResult(new ApiResult(ApiResult.Ok,new FolderStates(batch.Rows.Select(r=>new FolderStateOutcome(r.Path,"both","both",false,r.State!,"syncAgain",3,512,"lastKnown",["synced","both","pc","dropbox"],[])).ToArray(),pair.Rules))); }
            if(method=="pair.update" && input is PairUpdate update) { Updates.Add(update); return Task.FromResult(new ApiResult(ApiResult.Ok,pair with {Rules=pair.Rules with {Ignores=update.Ignores ?? pair.Rules.Ignores}})); }
            if(method=="folder.children" && input is FolderChildren read) {
                Reads.Add(read); if(ChildReply!=null) return ChildReply(); FolderChild[] entries=read.Side=="local" ? Created==null ? [new("C",false)] : [new("C",false),new(Created,true)] : [new("A",true),new("B",true),new("c",false)];
                return Task.FromResult(new ApiResult(read.Side=="local"?local:remote,entries));
            }
            throw new InvalidOperationException(method);
        }
    }
}

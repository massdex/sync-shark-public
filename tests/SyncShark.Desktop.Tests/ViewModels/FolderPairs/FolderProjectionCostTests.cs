using System.Collections;
using SyncShark.Core.Contracts;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>How often the page reads a pair's folder rules, and a click made while they are being read.</summary>
public sealed class FolderProjectionCostTests
{
    // One rule cannot tell a read per tick from a read per rule; two can, so larger sizes would show nothing more.
    [Theory, InlineData(1), InlineData(2)]
    public async Task Opening_rows_once_does_not_rescan_the_rules_for_each_visible_tick(int count) {
        var rules=new ReadCounter<Exclusion>(Enumerable.Range(0,count).Select(i=>new Exclusion($"Parent/Child{i}",Kept.Local)).ToArray());
        var info=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); info=info with {Definition=info.Definition with {Rules=info.Definition.Rules with {Exclusions=rules}}};
        var host=new ReleasedCommandHost([info]); var editor=Page(host,new RecordingDialogService()); await editor.LoadExclusions();
        Assert.Equal(count,editor.ExcludedPaths.Count); Assert.Equal(count,rules.Reads);
        foreach(var rule in editor.ExcludedPaths) Assert.False(editor.Tick(info.Definition,rule.Title,"local"));
        Assert.Null(editor.Tick(info.Definition,"Parent","local")); Assert.Equal(count,rules.Reads); Assert.Equal(0,host.Sends);
    }
    /// <summary>Listing a folder reads the other side for the two-sided mark only: the ticks shown are not made again. An open enumerator notices that they are.</summary>
    [Fact]
    public async Task Opening_a_folder_does_not_make_the_shown_ticks_again() {
        var info=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); info=info with {Definition=info.Definition with {Rules=info.Definition.Rules with {Exclusions=[new("Photos",Kept.Local)]}}};
        var host=new RecordingHost(new ReleasedCommandHost([info])); var editor=Page(host,new RecordingDialogService()); await editor.LoadExclusions();
        var top=new FolderNode(editor,info.Definition,"local",info.Definition.LocalRoot,"Pair",true);
        using var ticks=editor.Folders.Selection.Picks("local").GetEnumerator(); Assert.True(ticks.MoveNext());
        await top.Load.ExecuteAsync(); Assert.Equal(["local",SetExclusion.Remote],host.Streamed.OfType<FolderChildren>().Select(read=>read.Side));
        Assert.True(ticks.MoveNext()); Assert.False(ticks.MoveNext());
        await Click(editor,"local","Documents"); Assert.Equal(3,editor.Folders.Selection.Picks("local").Count);
    }
    [Fact]
    public async Task Click_on_indeterminate_leaf_while_index_loads_does_not_stage_a_removal() {
        var test = Environment.CurrentManagedThreadId;
        using var release = new ManualResetEventSlim();
        var rules = new ReadCounter<Exclusion>([new Exclusion("Leaf",Kept.Local)], () => { if (Environment.CurrentManagedThreadId != test) release.Wait(); });
        var info = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "a");
        info = info with { Definition = info.Definition with { Rules = info.Definition.Rules with { Exclusions = rules } } };
        var obsolete = info.Definition with {Rules=info.Definition.Rules with {Exclusions=[new("Leaf",Kept.Remote)]}};
        var host=new SelectionHost(obsolete,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("Leaf",true,Appeared:true)}))};
        var editor=Page(host,new RecordingDialogService()); await editor.LoadExclusions();
        var root=new FolderNode(editor,obsolete,"local",obsolete.LocalRoot,"Pair",true); await root.OpenChildren();
        test = Environment.CurrentManagedThreadId; // xUnit resumes the test on another thread after an await.
        var leaf=Assert.Single(root.Nodes)!; Assert.False(leaf.Included);
        Task click;
        try {
            editor.ShowSaved(info.Definition); _=editor.LoadExclusions();
            Assert.True(editor.LoadingExclusions); Assert.Null(leaf.Included);
            click = leaf.Toggle.ExecuteAsync(); Assert.False(click.IsCompleted);
        } finally { release.Set(); }
        await click;
        Assert.True(leaf.Included); Assert.True(editor.Tick(info.Definition,"Leaf","remote"));
    }
    /// <summary>A reply belongs to the rule set that requested it, not the one that is open when it arrives.</summary>
    [Fact]
    public async Task A_listing_that_finishes_under_other_rules_cannot_mark_a_return() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("Leaf",Kept.Local)]}};
        var pending=new TaskCompletionSource<ApiResult>(); var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>pending.Task};
        var editor=Page(host,new RecordingDialogService()); await editor.LoadExclusions();
        var listing=editor.Folders.Listing("local",pair.LocalRoot); Assert.False(listing.IsCompleted);
        editor.ShowSaved(pair with {Rules=pair.Rules with {Exclusions=[new("Leaf",Kept.Remote)]}}); await editor.LoadExclusions();
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Leaf",true,Appeared:true)})); await listing;
        Assert.True(new FolderNode(editor,pair,"local",@"C:\Pair\Leaf","Leaf",true).Included);
    }
    /// <summary>A listing reads the removals list only for a returned folder: never with none, and once for one or two.</summary>
    [Fact]
    public async Task A_listing_reads_the_removals_list_zero_times_without_a_returned_folder_and_once_for_one_or_two() {
        var reads=new List<int>();
        foreach(var returned in new[]{0,1,2}) {
            var removals=new ReadCounter<PendingRemoval>([new("Other",Side.Remote,"root")]);
            var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a").Definition;
            pair=pair with {Rules=pair.Rules with {Exclusions=[new("X1",Kept.Local),new("X2",Kept.Local)],Removals=removals}};
            var rows=Enumerable.Range(1,returned).Select(i=>new FolderChild($"X{i}",true,Appeared:true)).ToArray();
            var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,rows))};
            var editor=Page(host,new RecordingDialogService()); await editor.LoadExclusions();
            var before=removals.Reads;
            await editor.Folders.Listing("local",pair.LocalRoot);
            reads.Add(removals.Reads-before);
        }
        Assert.Equal(0,reads[0]); Assert.Equal(1,reads[1]); Assert.Equal(reads[1],reads[2]);
    }
    private sealed class ReadCounter<T>(T[] source, Action? beforeRead = null) : IReadOnlyList<T> {
        public int Reads {get; private set;}
        public int Count=>source.Length; public T this[int index]=>source[index];
        public IEnumerator<T> GetEnumerator() {beforeRead?.Invoke(); foreach(var rule in source) {Reads++;yield return rule;}}
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }
}

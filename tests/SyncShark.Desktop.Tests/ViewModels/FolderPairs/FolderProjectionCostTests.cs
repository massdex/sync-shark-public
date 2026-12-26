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
        var rules=new ReadCounter(Enumerable.Range(0,count).Select(i=>new Exclusion($"Parent/Child{i}",Kept.Local)).ToArray());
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
        using var release = new ManualResetEventSlim();
        var rules = new ReadCounter([new Exclusion("Unrelated")], () => release.Wait());
        var info = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "a");
        info = info with { Definition = info.Definition with { Rules = info.Definition.Rules with { Exclusions = rules } } };
        var editor = Page(new ReleasedCommandHost([info]), new RecordingDialogService());
        var obsolete = info.Definition with {Rules=info.Definition.Rules with {Exclusions=[new("Leaf",Kept.Local)]}};
        var leaf = new FolderNode(editor, obsolete, "local", System.IO.Path.Join(obsolete.LocalRoot,"Leaf"), "Leaf", true, appeared:true);
        Task click;
        try {
            Assert.True(editor.LoadingExclusions); Assert.Null(leaf.Included);
            click = leaf.Toggle.ExecuteAsync(); Assert.False(click.IsCompleted);
        } finally { release.Set(); }
        await click;
        Assert.True(leaf.Included);
    }
    private sealed class ReadCounter(Exclusion[] source, Action? beforeRead = null) : IReadOnlyList<Exclusion> {
        public int Reads {get; private set;}
        public int Count=>source.Length; public Exclusion this[int index]=>source[index];
        public IEnumerator<Exclusion> GetEnumerator() {beforeRead?.Invoke(); foreach(var rule in source) {Reads++;yield return rule;}}
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }
}

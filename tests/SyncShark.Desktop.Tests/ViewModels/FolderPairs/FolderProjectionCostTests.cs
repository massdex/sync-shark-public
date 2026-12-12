using System.Collections;
using System.Diagnostics;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using SyncShark.Core.Contracts;
using Xunit.Abstractions;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

public sealed class FolderProjectionCostTests(ITestOutputHelper output)
{
    [Theory, InlineData(10_000), InlineData(100_000)]
    public async Task Opening_rows_once_does_not_rescan_the_rules_for_each_visible_tick(int count) {
        var rules=new ReadCounter(Enumerable.Range(0,count).Select(i=>new Exclusion($"Parent/Child{i}",Kept.Local)).ToArray());
        var info=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a"); info=info with {Definition=info.Definition with {Rules=info.Definition.Rules with {Exclusions=rules}}};
        var host=new ReleasedCommandHost([info]);var external=new RecordingExternalActions();var clock=Stopwatch.StartNew();var allocated=GC.GetTotalAllocatedBytes();
        var editor=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external)); await editor.LoadExclusions(); clock.Stop();
        var bytes=GC.GetTotalAllocatedBytes()-allocated;
        Assert.Equal(count,editor.ExcludedPaths.Count); Assert.Equal(count,rules.Reads);
        foreach(var rule in editor.ExcludedPaths.Take(50)) Assert.False(editor.Tick(info.Definition,rule.Title,"local"));
        Assert.Null(editor.Tick(info.Definition,"Parent","local")); Assert.Equal(count,rules.Reads); Assert.Equal(0,host.Sends);
        output.WriteLine($"rules={count} enumerated={rules.Reads} hostCalls={host.Sends} rows={editor.ExcludedPaths.Count} elapsedMs={clock.ElapsedMilliseconds} processAllocatedBytes={bytes}");
    }
    [Fact]
    public async Task Click_on_indeterminate_leaf_while_index_loads_does_not_stage_a_removal() {
        using var release = new ManualResetEventSlim();
        var rules = new ReadCounter([new Exclusion("Unrelated")], () => release.Wait());
        var info = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "a");
        info = info with { Definition = info.Definition with { Rules = info.Definition.Rules with { Exclusions = rules } } };
        var host = new ReleasedCommandHost([info]); var external = new RecordingExternalActions();
        var editor = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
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

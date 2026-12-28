using System.IO;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>The folders chosen in an editor and what they mean for the pair.</summary>
public sealed class FolderSelectionTests
{
    [Fact]
    public void Listing_evidence_belongs_to_the_exclusions_at_browse_time() {
        var pair=TestSupport.TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","a").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("Leaf",Kept.Local)]}};
        Assert.True(FolderListings.SameRules(pair,pair with {Name="Pair B"}));
        Assert.True(FolderListings.SameRules(pair,pair with {Rules=pair.Rules with {Exclusions=[new("Leaf",Kept.Local)]}}));
        Assert.False(FolderListings.SameRules(pair,pair with {Rules=pair.Rules with {Exclusions=[new("Leaf",Kept.Remote)]}}));
        Assert.False(FolderListings.SameRules(pair,null));
    }
    /// <summary>Checks that choosing the common parent preserves unticked siblings.</summary>
    [Theory,InlineData("local",@"C:\P","remote","/P",FolderStateChange.PcOnly),InlineData("remote","/P","local",@"C:\P",FolderStateChange.DropboxOnly)]
    public async Task Choosing_the_common_parent_preserves_unticked_siblings(string side,string root,string other,string otherRoot,string excludedState) {
        var selection=new FolderSelection(); selection.PickRoot(other,otherRoot);
        foreach(var name in new[]{"A","B"}) selection.SetFolder(side,FolderSelection.Child(side,root,name),true);
        selection.PickRoot(side,root);
        Assert.Equal(root,selection.Root(side));
        var rows=await selection.Project((_,_)=>Task.FromResult<FolderChild[]>([new("A",true),new("B",true),new("C",true)]));
        Assert.Equal(new FolderStateChange("C",excludedState),Assert.Single(rows));
    }
    /// <summary>Checks that choosing an unticked child starts a selection at that child.</summary>
    [Theory,InlineData(true),InlineData(false)]
    public void Choosing_an_unticked_child_starts_a_selection_at_that_child(bool explicitHole) {
        var selection=new FolderSelection();
        if(explicitHole) { selection.SetFolder("remote","/P",true); selection.SetFolder("remote","/P/C",false); }
        else foreach(var path in new[]{"/P/A","/P/B"}) selection.SetFolder("remote",path,true);
        selection.PickRoot("remote","/P/C");
        Assert.Equal("/P/C",selection.Root("remote"));
        Assert.True(selection.Tick("remote","/P/C"));
    }
    /// <summary>Checks that a chosen folder is the root, and whole, when the only tick below it would make a deeper item the root.</summary>
    [Theory,InlineData("local",@"C:\P","A.txt"),InlineData("local",@"C:\P","Q/A"),InlineData("remote","/P","A.txt"),InlineData("remote","/P","Q/A")]
    public void Choosing_a_folder_with_one_tick_below_takes_the_whole_folder(string side,string root,string ticked) {
        var selection=new FolderSelection(); selection.SetFolder(side,FolderSelection.Child(side,root,ticked),true);
        selection.PickRoot(side,root);
        Assert.Equal(root,selection.Root(side));
        Assert.True(selection.Tick(side,root));
    }
    [Theory,InlineData(4),InlineData(240)]
    public async Task Mixed_depth_branches_share_parent_listings_and_do_not_inventory_selected_subtrees(int width) {
        var selection=new FolderSelection(); var cache=new FolderListings(); var calls=new Dictionary<string,int>();
        string pc=@"C:\Work", dbx="/Team";
        foreach(var (side,root) in new[]{("local",pc),("remote",dbx)}) foreach(var path in new[]{"A","Q/B"}) selection.SetFolder(side,FolderSelection.Child(side,root,path),true);
        Assert.Equal(pc,selection.Root("local")); Assert.Equal(dbx,selection.Root("remote")); Assert.Null(selection.Tick("remote","/Team/Q"));
        Task<FolderChild[]> List(string side,string address)=>cache.Get(side,address,()=> {
            calls[address]=calls.GetValueOrDefault(address)+1;
            FolderChild[] rows=address.EndsWith("Q")?[new("B",true),new("Loose",false)]:[new("A",true),new("Q",true),..Enumerable.Range(0,width).Select(n=>new FolderChild($"D{n}",true))];
            return Task.FromResult(rows);
        });
        await List("local",pc); var rows=await selection.Project(List); await List("remote",dbx);
        Assert.Equal(width+1,rows.Length);Assert.Contains(rows,r=>r.Path=="Q/Loose");Assert.All(rows,r=>Assert.Equal(FolderStateChange.NotSynced,r.State));
        Assert.Equal(4,calls.Count);Assert.All(calls.Values,n=>Assert.Equal(1,n));
        cache=new(); Assert.Equal(rows,await selection.Project(List));Assert.All(calls.Values,n=>Assert.Equal(2,n));
    }
    [Theory,InlineData(true,true,null),InlineData(false,true,FolderStateChange.PcOnly),InlineData(true,false,FolderStateChange.DropboxOnly),InlineData(false,false,FolderStateChange.NotSynced)]
    public async Task Independent_holes_project_the_kept_side(bool local,bool remote,string? state) {
        var choices=new FolderSelection();choices.SetFolder("local",@"C:\Work",true); Assert.Equal("",choices.Root("remote"));
        choices.SetFolder("remote","/Team",true);choices.SetFolder("local",@"C:\Work\A",local);Assert.True(choices.Tick("remote","/Team/A"));choices.SetFolder("remote","/Team/A",remote);
        var rows=await choices.Project((_,_)=>Task.FromResult<FolderChild[]>([new("A",true)]));
        if(state==null) Assert.Empty(rows);else Assert.Equal(new FolderStateChange("A",state),Assert.Single(rows));
        Assert.Equal(@"C:\Work",choices.Root("local")); Assert.True(choices.Tick("local",@"C:\Work\AB"));
    }
    [Fact]
    public void Clear_shrink_cross_volume_and_namespace_roots() {
        var s=new FolderSelection(); foreach(var path in new[]{"/A","/AB"})s.SetFolder("remote",path,true);
        Assert.Equal("/",s.Root("remote"));s.SetFolder("remote","/a",false);Assert.Equal("/AB",s.Root("remote"));s.SetFolder("remote","/AB",false);Assert.Equal("",s.Root("remote"));
        s.SetFolder("local",@"C:\A",true);s.SetFolder("local",@"C:\AB",true);Assert.Equal(@"C:\",s.Root("local"));s.SetFolder("local",@"D:\B",true);Assert.Throws<InvalidDataException>(()=>s.Root("local"));
        s.SetFolder("local",@"D:\B",false);Assert.Equal(@"C:\",s.Root("local"));s.Replace("local",@"\\server\one\A");s.SetFolder("local",@"\\server\two\A",true);Assert.Throws<InvalidDataException>(()=>s.Root("local"));
    }
    [Fact]
    public async Task Overlapping_reads_share_the_fetch_and_failed_read_can_retry() {
        var cache=new FolderListings();var gate=new TaskCompletionSource<FolderChild[]>();int calls=0;
        Task<FolderChild[]> Fetch(){calls++;return gate.Task;}
        var a=cache.Get("remote","/A",Fetch);var b=cache.Get("remote","/a",Fetch);Assert.Equal(1,calls);gate.SetException(new IOException());
        await Assert.ThrowsAsync<IOException>(()=>a);await Assert.ThrowsAsync<IOException>(()=>b);Assert.False(cache.ContainsFolder("remote","/A","B"));
        gate=new();gate.SetResult([new("B",true),new("File",false)]);await cache.Get("remote","/A",Fetch);Assert.Equal(2,calls);Assert.True(cache.ContainsFolder("remote","/A","b"));Assert.False(cache.ContainsFolder("remote","/A","File"));
    }
}

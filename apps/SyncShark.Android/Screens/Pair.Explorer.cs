using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.OS;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private readonly FolderSelection selection=new();
    private FolderListings listings=new();
    private bool projectUnchanged;
    private readonly Dictionary<(string,string),FolderChild[]> expanded=new();
    private static string Endpoint(PairDef p,string side)=>side==OptionKeys.LocalValue?p.LocalRoot:p.RemoteRoot;
    private void RestoreSelection(Bundle state) {
        selection.Load(saved);
        foreach(var side in FolderSides) {
            if(state?.GetStringArray(side+".picks") is not {} picks) continue;
            selection.Replace(side,""); var holes=state.GetStringArray(side+".holes")??[];
            var included=picks.ToHashSet(PathNames.Comparer);
            foreach(var path in picks.Concat(holes).OrderBy(x=>x.Length)) selection.SetFolder(side,path,included.Contains(path));
        }
    }
    private void InvalidateFolders() { listings=new(); expanded.Clear(); }
    private void ChangeAccount(string account) { treeFocus.Remove(SetExclusion.Remote); projectUnchanged=false; selection.Replace(SetExclusion.Remote,""); draft=PairDraft.WithAccount(draft,account); InvalidateFolders(); }
    private void DeriveRoots() { draft=draft with { LocalRoot=selection.Root(OptionKeys.LocalValue),RemoteRoot=selection.Root(SetExclusion.Remote) }; projectUnchanged=!Fresh && !Moving && selection.Differs(saved); }
    private string SavedPath(string side,string path)=> Fresh || Moving ? null : FolderSelection.Relative(side,Endpoint(saved,side),path);
    /// <summary>One folder's rows. The same folder on the other side only decides marks, so it is read after them and the rows never wait for it.</summary>
    private async Task<FolderChild[]> BrowseChildren(string side,string address) {
        var snapshot=listings; var rows=await List(snapshot,side,address);
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        if(rows.Any(c=>c.IsFolder) && Endpoint(draft,other).Length!=0 && FolderSelection.Relative(side,Endpoint(draft,side),address) is {} relative)
            ui.Run(()=>ReadMarks(snapshot,other,FolderSelection.Child(other,Endpoint(draft,other),relative)));
        return rows;
    }
    private async Task ReadMarks(FolderListings snapshot,string side,string address) {
        // Absence or failure on the opposite side is not evidence of a second copy.
        try { await List(snapshot,side,address); } catch(Exception error) when(InlineFolderLoad.Expected(error)) { LogFiles.Report(nameof(FolderChildren),error); return; }
        if(snapshot!=listings || !Alive) return;
        phone?.Paint(); browser?.Paint(); foreach(var tree in inlineTrees.Values) tree.Mark();
    }
    private Task<FolderChild[]> List(string side,string address)=>List(listings,side,address);
    private Task<FolderChild[]> List(FolderListings snapshot,string side,string address)=>snapshot.Get(side,address,()=>Read(side,address));
    private async Task<FolderChild[]> Read(string side,string address) {
        var rel=SavedPath(side,address); if(side==OptionKeys.LocalValue) FolderAccess.RequireAvailable(address);
        var result=new List<FolderChild>(); bool account=side==SetExclusion.Remote && rel==null;
        var request=account ? new FolderChildren(null,null,address.Trim('/'),true,draft.ConnectionId) : new FolderChildren(rel==null?null:saved.Id,side,rel??address,true,SingleSide:true);
        var reply=await ui.Host.Request(ScreenHost.Method(nameof(FolderChildren)),request,page=>{result.AddRange(ScreenHost.Value<FolderChild[]>(page));return Task.CompletedTask;});
        if(!reply.IsOk()) throw InlineFolderLoad.Refused(reply);
        if(!account) result.AddRange(ScreenHost.Value<FolderChild[]>(reply.Value));
        return FolderPicker.ListOrder(FolderPicker.Listable(result),StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}

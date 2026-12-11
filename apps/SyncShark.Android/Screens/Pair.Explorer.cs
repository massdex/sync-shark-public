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
    private Task<FolderChild[]> BrowseChildren(string side,string address,FolderListings snapshot=null) {
        snapshot??=listings;return BrowseChildren(draft,side,address,(s,p)=>List(snapshot,s,p));
    }
    internal static async Task<FolderChild[]> BrowseChildren(PairDef pair,string side,string address,Func<string,string,Task<FolderChild[]>> list) {
        var rows=await list(side,address);
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        if(rows.Any(c=>c.IsFolder) && Endpoint(pair,other).Length!=0 && FolderSelection.Relative(side,Endpoint(pair,side),address) is {} relative) {
            // Absence or failure on the opposite side is not evidence of a second copy.
            try { await list(other,FolderSelection.Child(other,Endpoint(pair,other),relative)); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.ComponentModel.WarningException) { }
        }
        return rows;
    }
    private Task<FolderChild[]> List(string side,string address)=>List(listings,side,address);
    private Task<FolderChild[]> List(FolderListings snapshot,string side,string address)=>snapshot.Get(side,address,async()=> {
        var rel=SavedPath(side,address); if(side==OptionKeys.LocalValue) FolderAccess.RequireAvailable(address);
        var result=new List<FolderChild>(); bool account=side==SetExclusion.Remote && rel==null;
        var request=account ? new FolderChildren(null,null,address.Trim('/'),true,draft.ConnectionId) : new FolderChildren(rel==null?null:saved.Id,side,rel??address,true,SingleSide:true);
        var reply=await ui.Host.Request(ScreenHost.Method(nameof(FolderChildren)),request,page=>{result.AddRange(ScreenHost.Value<FolderChild[]>(page));return Task.CompletedTask;});
        if(!reply.IsOk()) throw new IOException(ScreenHost.Failure(reply));
        if(!account) result.AddRange(ScreenHost.Value<FolderChild[]>(reply.Value));
        return FolderPicker.ListOrder(FolderPicker.Listable(result),StringComparer.CurrentCultureIgnoreCase).ToArray();
    });
}

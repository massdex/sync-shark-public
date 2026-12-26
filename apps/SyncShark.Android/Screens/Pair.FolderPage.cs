using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.OS;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private Bundle? opening;
    private PhoneFolderPicker? phone;
    private FolderListings listings=new();
    private readonly Dictionary<(string,string),FolderChild[]> expanded=new();
    private static readonly string[] FolderSides=[OptionKeys.LocalValue,SetExclusion.Remote];

    internal void BrowseSystemFolder(string path) => phone?.Browse(path);
    internal void ShowPhoneRefusal(string message) => phone?.ShowRefusal(message);
    private void BrowsePhone(string path,Bundle? restored=null,string query="")
    {
        if (!FolderAccess.Allowed) { FolderAccess.OpenSettings(ui); return; }
        BeginFolderPage(restored);
        phone=new(ui,EndFolderPage,(address,child,refresh)=>FolderModel(OptionKeys.LocalValue,address,child,refresh),
            address=>BrowseChildren(OptionKeys.LocalValue,address),null,InvalidateFolders,FolderPageChanged) { Syncs=!Fresh && !Moving };
        phone.Show(path,query);
    }
    private void BeginFolderPage(Bundle? restored)
    {
        if(ui is PairActivity) form.CloseHeader();
        opening=restored ?? new Bundle();
        if(restored==null) StoreFolderState(opening);
        ui.InvalidateOptionsMenu();
    }
    private void EndFolderPage(bool keep)
    {
        if(!keep) { RestoreFolderState(opening); ShowStates(); }
        opening=null; phone=null; Render();
    }
    private void StoreFolderState(Bundle state)
    {
        state.PutString("local",draft.LocalRoot); state.PutString("remote",draft.RemoteRoot);
        state.PutBoolean("scopeChanged",projectUnchanged); StoreFolders(state);
        if(FromStates) return; // Its ticks are made from the states again.
        foreach(var side in FolderSides) {
            var picks=selection.Picks(side);
            state.PutStringArray(side+".picks",picks.Where(p=>p.Value).Select(p=>p.Key).ToArray());
            state.PutStringArray(side+".holes",picks.Where(p=>!p.Value).Select(p=>p.Key).ToArray());
        }
    }
    private void RestoreFolderState(Bundle? state)
    {
        draft=draft with {LocalRoot=state?.GetString("local")??saved.LocalRoot,RemoteRoot=state?.GetString("remote")??saved.RemoteRoot};
        projectUnchanged=state?.GetBoolean("scopeChanged")==true;
        options.Clear(); RestoreFolders(state); RestoreSelection(state);
    }
    private bool FolderPageChanged()
    {
        if(opening==null) return false; // No folder page is open.
        foreach(var side in FolderSides) {
            if(Endpoint(draft,side)!=opening.GetString(side)) return true;
            if(FromStates) continue; // Then the states below say it all.
            var picks=selection.Picks(side); var yes=opening.GetStringArray(side+".picks")??[]; var no=opening.GetStringArray(side+".holes")??[];
            if(yes.Length+no.Length!=picks.Count || yes.Any(p=>!picks.TryGetValue(p,out var value)||!value) || no.Any(p=>!picks.TryGetValue(p,out var value)||value)) return true;
        }
        var paths=opening.GetStringArray("paths")??[];
        return paths.Length!=folders.Staged.Count || paths.Any(path=>{
            var row=opening.GetBundle("folder:"+path);
            return !folders.Staged.TryGetValue(path,out var value) || row==null || value!=row.GetString("state") || Options(path)!=FolderOptions(row);
        }) || projectUnchanged!=opening.GetBoolean("scopeChanged");
    }
    private void InvalidateFolders() { listings=new(); expanded.Clear(); }
    /// <summary>One folder's rows. The same folder on the other side only decides what the rows say, those of files too, so it is read after them and the rows never wait for it.</summary>
    private async Task<FolderChild[]> BrowseChildren(string side,string address) {
        var snapshot=listings; var rows=await List(snapshot,side,address);
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        if(rows.Length!=0 && Endpoint(draft,other).Length!=0 && FolderSelection.Relative(side,Endpoint(draft,side),address) is {} relative)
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

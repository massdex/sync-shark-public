using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The pair page's Dropbox chooser: ticks, texts, Save and discard over one account walker.</summary>
internal sealed class PairBrowser(ScreenActivity ui, string account, Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>> call)
{
    private static Task<ApiResult> HostRequest(string method,object input,CancellationToken token,Func<JsonElement,Task>? page) =>
        new ScreenHost(token).Request(method,input,page);
    private Action<bool>? finish;
    private Func<bool> changed = () => false;
    private DropboxBrowser? walker;
    internal Func<string,FolderChild,Action,FolderRow>? Model;
    internal Func<string,Task<FolderChild[]>>? Children;
    internal Action? Created;
    /// <summary>Whether the folders belong to a pair that already syncs; the page then says what unticking does.</summary>
    internal bool Syncs;
    private FolderItems? items;
    private (FolderChild Child,string Path)[] destinations = [];
    private (bool Reading,string? Failed) read;
    /// <summary>Creates a browser scoped to a single account.</summary>
    internal static PairBrowser AccountRoot(ScreenActivity ui,string account,
        Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>>? request = null) => new(ui,account,request ?? HostRequest);

    internal void Store(Bundle state)
    {
        if (finish == null || walker == null) return;
        state.PutString("browserPath",walker.Path); state.PutString("browserQuery",walker.Query);
    }
    internal void Show(string start, string query, Action<bool> closed, Func<bool> changed)
    {
        finish = closed; this.changed = changed;
        var root = FolderNavigation.Open(ui,ClientText.Get(ClientKey.DropboxFolderBrowserTitle),Syncs,Close);
        walker ??= new(ui,account,call,Shown); walker.Children=Children; walker.Created=Created;
        items=new(root,walker.Navigate);
        var refresh=FolderNavigation.Sign(root,Resource.Id.folder_refresh,GlyphPaths.Refresh,ClientKey.Refresh); refresh.Visibility=ViewStates.Visible;
        refresh.Click+=(_,_)=>{ LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.Refresh)); Created?.Invoke(); walker.Refresh(); }; // drops what the pair has listed so far; the ticks stay
        root.FindViewById(Resource.Id.folder_search_box)!.SaveEnabled=FolderNavigation.DropboxSearch(ui,root,query,text=>walker.Search(text)).SaveEnabled=false; // the page stores the search itself
        walker.Show(root,start,query);
    }
    private string Shown(IReadOnlyList<FolderChild> rows,string path,string query,ApiResult? reply)
    {
        destinations=rows.Count==0 ? [] : Results(rows,path,query);
        read=(reply==null,reply==null || reply.IsOk() ? null : Line(ui,destinations.Length,reply)); Paint();
        return ""; // the page says it below its rows
    }
    /// <summary>What an answered read or search says beside its rows; "" when the rows say it all. The walker puts a message that is safe to show into its own failed reply.</summary>
    internal static string Line(ScreenActivity ui,int rows,ApiResult reply) => reply.IsOk() ? rows==0 ? ui.GetString(Resource.String.editor_empty) : ""
        : reply.Status==ApiResult.Partial ? ui.GetString(Resource.String.editor_partial) : ScreenHost.DisplayRefusal(reply) ?? reply.Value as string ?? ui.GetString(Resource.String.request_not_completed);

    internal static bool ValidName([NotNullWhen(true)] string? name) => !string.IsNullOrWhiteSpace(name) && PathNames.IsSingleSegment(name);
    internal static void AskName(Activity activity,string destination,Func<string,Task<string?>> createChild,(string Title,string Hint,string Text)? rename=null)
    {
        var (title,hint,text)=rename ?? (ClientText.Get(ClientKey.NewFolderAction),ClientText.Get(ClientKey.FolderName),"");
        var field=new Google.Android.Material.TextField.TextInputLayout(activity);
        var input=new Google.Android.Material.TextField.TextInputEditText(activity); input.Id = Resource.Id.picker_child_name; input.SetSingleLine(); input.Text=text;
        field.Hint=hint; field.AddView(input);
        var dialog=DetailSheet.Confirmation(activity).SetTitle(title)
            .SetMessage(destination).SetView(field).SetNegativeButton(ClientText.Get(ClientKey.Cancel),(_,_)=>{})
            .SetPositiveButton(rename==null ? activity.GetString(Resource.String.picker_create) : title,null).Dialog;
        dialog.Show(); var button=dialog.FindViewById<Button>(global::Android.Resource.Id.Button1)!; var cancel=dialog.FindViewById<Button>(global::Android.Resource.Id.Button2)!;
        button.Click+=async (_,_)=>{
            var name=input.Text!;
            var wrong=(rename==null ? null : RenameCheck.Local(name.Trim())) ?? (ValidName(name) ? null : activity.GetString(Resource.String.picker_invalid));
            if(wrong!=null) {
                LogFiles.Result(rename==null ? nameof(ClientKey.NewFolderAction) : nameof(ClientKey.Rename),ApiResult.Invalid);
                field.Error=wrong; return;
            }
            button.Enabled=false; dialog.SetCancelable(false); cancel.Enabled=false;
            try {
                var error=await createChild(name);
                if(error==null) dialog.Dismiss(); else field.Error=error;
            } catch(Exception e) when(InlineFolderLoad.Expected(e) || e is System.OperationCanceledException) {
                if(rename!=null) LogFiles.Result(nameof(ClientKey.Rename),e is System.OperationCanceledException ? ApiResult.Cancelled : ApiResult.Failed);
                field.Error=activity.GetString(Resource.String.request_not_completed);
            } finally { if(dialog.IsShowing) { button.Enabled=true; dialog.SetCancelable(true); cancel.Enabled=true; } }
        };
    }
    internal void Paint() {
        if(walker==null || items==null) return; // not shown yet
        items.Update(walker.Path,walker.Path.Length==0 ? ClientText.Get(ClientKey.DropboxTop) : PathNames.Name(walker.Path),destinations,walker.Query.Length!=0,Model,Paint);
        items.Say(read.Reading,read.Failed,walker.Query.Trim(),walker.Refresh);
    }
    private void Close(bool keep)
    {
        var callback=finish; Detach(); callback?.Invoke(keep);
    }
    internal void Detach() { finish=null; walker?.Stop(); }
    internal void Back() => FolderNavigation.Back(ui,changed,()=>Close(false));
    internal static (FolderChild Child,string Path)[] Results(IReadOnlyList<FolderChild> rows,string here,string query)
    {
        var names=StringComparer.CurrentCultureIgnoreCase;var children=FolderPicker.Listable(rows).Where(r=>r.IsFolder);
        if(query.Length==0)return FolderPicker.ListOrder(children,names).Select(r=>(r,PathNames.Child(here,r.Name))).ToArray();
        var found=new List<(FolderChild Child,string Path)>();
        foreach(var child in children) if(FolderPicker.Found(child,FolderPicker.Location) is {} path) found.Add((child,path));
        return FolderPicker.ResultOrder(found,r=>r.Child.Name,r=>r.Path,names).ToArray();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Call = System.Func<string,object,System.Threading.CancellationToken,System.Func<System.Text.Json.JsonElement,System.Threading.Tasks.Task>?,System.Threading.Tasks.Task<SyncShark.Cli.Shared.Api.ApiResult>>;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Screens;

/// <summary>Puts small pictures in place of the file signs of one account's rows on screen. <paramref name="failed"/> gets the reason of a failed batch and its Retry, which asks for the pictures only; null when that no longer holds.</summary>
internal sealed class FilesThumbnails(ScreenActivity ui,ListView list,string account,Call call,Action<(string Reason,Action Retry)?> failed)
{
    private readonly FolderQuery batch=new(ui);
    // The rows whose present item was asked for, each with the tint of its sign, which a picture does not take.
    private readonly Dictionary<View,ColorStateList?> asked=[];
    // While a batch runs, after a failed one until Retry or another folder, and while the page is away, a row that comes on screen starts nothing.
    private bool held;

    /// <summary>The row got another item, and with it that item's sign.</summary>
    internal void Rebound(View row) { if(asked.Remove(row,out var tint)) Icon(row).ImageTintList=tint; }
    internal void Shown(View row,Target target) { if(!held && target.Item.Thumbnail && !asked.ContainsKey(row)) Ask(); }
    /// <summary>Ends the running batch and forgets a failed one: for another folder, and when the page is left or is back. Rows ask only while the page is <paramref name="visible"/>.</summary>
    internal void Cancel(bool visible) { batch.Cancel(); held=!visible; failed(null); }

    private void Ask() { held=true; batch.Start(Load); }
    private static ImageView Icon(View row)=>row.FindViewById<ImageView>(Resource.Id.row_icon)!;
    private IEnumerable<(View Row,Target Target)> Waiting()=>FilesRows.OnScreen(list).Where(r=>r.Target.Item.Thumbnail && !asked.ContainsKey(r.Row));
    private async Task Load(CancellationToken token)
    {
        await Task.Yield(); // A row asks while the list lays it out; only afterwards is it in the list.
        try {
            // The rows that came on screen during a batch make the next one.
            while(!token.IsCancellationRequested && Waiting().Select(r=>r.Target).ToHashSet() is { Count:>0 } items) {
                var pictures=new Dictionary<string,Bitmap?>(StringComparer.Ordinal);
                var reply=await call(ScreenHost.Method(nameof(ItemThumbnails)),new ItemThumbnails(account,[..items.Select(i=>i.Path)],ThumbnailSize.List),token,frame=>{
                    var picture=ScreenHost.Value<Thumbnail>(frame); pictures[picture.Path]=Decoded(picture.Jpeg); return Task.CompletedTask;
                });
                if(token.IsCancellationRequested) return;
                if(!reply.IsOk()) throw InlineFolderLoad.Refused(reply);
                foreach(var (row,target) in Waiting().Where(r=>items.Contains(r.Target))) {
                    var icon=Icon(row); asked.Add(row,icon.ImageTintList);
                    if(pictures.GetValueOrDefault(target.Path) is {} picture) { icon.ImageTintList=null; icon.SetImageBitmap(picture); }
                }
            }
            if(!token.IsCancellationRequested) held=false;
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            if(token.IsCancellationRequested) return;
            failed((LogFiles.Report(nameof(ItemThumbnails),e),()=>{ failed(null); Ask(); }));
        }
    }
    // A picture that cannot be read leaves its row the sign and does not stop the others.
    private static Bitmap? Decoded(string? jpeg)
    {
        if(jpeg==null) return null;
        try { var bytes=Convert.FromBase64String(jpeg); return BitmapFactory.DecodeByteArray(bytes,0,bytes.Length); }
        catch(FormatException) { return null; }
    }
}

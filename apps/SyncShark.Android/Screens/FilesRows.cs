using System;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Shows accounts, folders and files through the shared recycled table.</summary>
internal sealed class FilesRows(ScreenActivity ui,Action<FilesRows.Target> open,FilesActions actions)
    : ActivityTable<FilesRows.Target,string>(ui,open)
{
    /// <summary>One row: an account, or an item with the folder it lies in and its path inside the account.</summary>
    internal sealed record Target(FolderChild Item,string Folder,string Path,AccountInfo? Account=null);
    /// <summary>Puts small pictures in the rows; without it every row keeps its sign.</summary>
    internal FilesThumbnails? Pictures;
    /// <summary>The rows in the list on screen, each with the item it shows.</summary>
    internal static IEnumerable<(View Row,Target Target)> OnScreen(ListView list)
    {
        // The rows of the actions below the list have no item.
        for(int i=0;i<list.ChildCount;i++) if(((ViewGroup)list.GetChildAt(i)!).GetChildAt(0) is {} row && Entry(row) is {} target) yield return (row,target);
    }
    protected override string Key(Target target)=>target.Account?.Id ?? target.Path;
    protected override void Bind(View row,Target target)
    {
        var item=target.Item; var ui=row.Context!;
        ListRow.Bind(row,target.Account!=null ? ActivityIcon.Dropbox() : ActivityIcon.Sign(ui,
            item.Deleted==true ? GlyphPaths.Discard : GlyphPaths.For(item.IsFolder ? FileGroup.Folders : FileTypes.FromExtension(System.IO.Path.GetExtension(item.Name)))),item.Name,Facts(ui,target));
        // Only a search result carries its folder; in a listing the path above says it.
        ListRow.Facts(row,item.Folder==null ? null : FolderPicker.ChosenRoot(target.Folder),null,null);
        row.FindViewById(Resource.Id.row_completed)!.Visibility=ViewStates.Gone;
        row.FindViewById(Resource.Id.activity_menu)!.ContentDescription=string.Format(ui.GetString(Resource.String.notice_actions_for),item.Folder==null ? item.Name : FolderPicker.ChosenRoot(target.Path));
        Pictures?.Rebound(row);
    }
    // A tick is no part of the row's data, so it is set each time the row is shown. Its box takes the place of the dots.
    public override View GetView(int position,View? recycled,ViewGroup? parent)
    {
        var view=base.GetView(position,recycled,parent); var row=((ViewGroup)view).GetChildAt(0)!; var box=view.FindViewById<CheckBox>(global::Android.Resource.Id.Checkbox);
        if(box==null) {
            box=new Google.Android.Material.CheckBox.MaterialCheckBox(row.Context){Id=global::Android.Resource.Id.Checkbox,Clickable=false,Focusable=false}; ListRow.Trailing(row).AddView(box);
            row.LongClick+=(_,e)=>{ var held=Entry(row); e.Handled=held is { Account:null }; if(e.Handled) actions.Tick(held!); };
        }
        bool? ticked=actions.Ticked(this[position]); box.Checked=row.Selected=ticked==true; box.Visibility=ticked==null ? ViewStates.Gone : ViewStates.Visible;
        row.FindViewById(Resource.Id.activity_menu)!.Visibility=ticked!=null || this[position].Account!=null ? ViewStates.Gone : ViewStates.Visible;
        Pictures?.Shown(row,this[position]);
        return view;
    }
    protected override void Menu(View anchor,Target target)=>actions.Details(target);
    /// <summary>The line under a name: used space, or the kind of a folder, or a file's size and date.</summary>
    internal static string Facts(Context ui,Target target)
    {
        if(target.Account is {} account) return ClientText.FormatSpace(ClientKey.FilesSpaceFormat,account.UsedBytes,account.TotalBytes);
        if(target.Item.Deleted==true) return ClientText.Get(ClientKey.FilesDeleted);
        if(target.Item.IsFolder) return ClientText.Get(ClientKey.FilesFolder);
        var facts=new[]{target.Item.Size is {} bytes ? ClientText.FormatSize((ulong)bytes) : null,
            target.Item.Modified is {} time ? RunLineText.LocalTime(DateTimeOffset.FromUnixTimeSeconds(time)) : null}.Where(fact=>fact!=null).ToArray();
        return facts.Length==0 ? ClientText.Get(ClientKey.FilesFile) : string.Join(ui.GetString(Resource.String.row_separator),facts);
    }
}

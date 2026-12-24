using System;
using System.Collections.Generic;
using System.Linq;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Paints a folder page: the folder on screen with its own tick, its folders one step to the right, and below them why there are none yet. Rows keep their controls across draft changes, keyed by their physical address.</summary>
internal sealed class FolderItems
{
    private sealed record Item(string Path,string Title,FolderRow Model,bool Here);
    private readonly LinearLayout column, below;
    private readonly StableRows<(string,bool),Item> rows;
    private readonly Drawable.ConstantState folder, next; // one picture each, however many rows show it
    // A folder keeps what its row said about it while its own page is open; the page itself has no row that could say it.
    private readonly Dictionary<string,FolderChild> opened=new();
    private (FolderChild Child,string Path)[] listed=[];
    private (bool Reading,string Failed,string Query,bool Empty) said;
    internal FolderItems(View root,Action<string> open) {
        column=root.FindViewById<LinearLayout>(Resource.Id.folder_children); below=root.FindViewById<LinearLayout>(Resource.Id.folder_below);
        folder=ActivityIcon.Sign(root.Context,GlyphPaths.For(FileGroup.Folders)).GetConstantState();
        var arrow=ActivityIcon.Sign(root.Context,GlyphPaths.Next); arrow.AutoMirrored=true; next=arrow.GetConstantState();
        rows=new(column,item=>(item.Path,item.Here),item=>item.Here ? CreateHere() : CreateChild(item.Path,open),
            (row,item)=>FolderRow.Bind(row,item.Title,item.Model,folder.NewDrawable(row.Resources)));
    }
    /// <summary>Shows the folder at <paramref name="path"/> and its folders; a search result has its path as its name.</summary>
    internal void Update(string path,string title,(FolderChild Child,string Path)[] entries,bool searching,Func<string,FolderChild,Action,FolderRow> model,Action changed)
    {
        listed=entries;
        rows.Update([new(path,title,model?.Invoke(path,opened.GetValueOrDefault(path) ?? new FolderChild(title,true),changed),true),
            ..entries.Select(e=>new Item(e.Path,searching?e.Path:e.Child.Name,model?.Invoke(e.Path,e.Child,changed),false))]);
    }
    /// <summary>Says below the rows that they are still read, why some or all are missing, with Retry, or that there are none. Call it after <c>Update</c>.</summary>
    internal void Say(bool reading,string failed,string query,Action retry)
    {
        var now=(reading,failed,query,listed.Length==0); if(now==said) return; // a tick leaves the line and its button alone
        said=now; below.RemoveAllViews(); var ui=below.Context;
        if(reading) below.AddView(InlineFolderLoad.Loading(ui));
        else if(failed!=null) below.AddView(InlineFolderLoad.Failed(ui,failed,retry));
        else if(listed.Length==0 && query.Length!=0) below.AddView(new TextView(ui){Text=ClientText.Format(ClientKey.FilesNoResults,query)});
        else if(listed.Length==0) EmptyState.Show(below,ui.GetString(Resource.String.editor_empty),ui.GetString(Resource.String.editor_empty_files));
    }
    private View CreateHere()
    {
        var row=Create(null); var ui=row.Context; int line=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_outline_width);
        row.FindViewById<TextView>(Resource.Id.row_title).SetTextAppearance(Resource.Style.RowTitle);
        // Only the lower side of the frame stays inside the row.
        var frame=new GradientDrawable(); frame.SetStroke(line,new global::Android.Graphics.Color(MaterialColors.GetColor(ui,Resource.Attribute.colorOutlineVariant,nameof(FolderItems))));
        row.Background=new InsetDrawable(frame,-line,-line,-line,0);
        return row;
    }
    private View CreateChild(string path,Action<string> open)
    {
        var row=Create(()=>{ opened[path]=listed.First(e=>e.Path==path).Child; open(path); });
        row.SetPaddingRelative(row.PaddingStart+row.Resources.GetDimensionPixelSize(Resource.Dimension.folder_indent),row.PaddingTop,row.PaddingEnd,row.PaddingBottom);
        var arrow=row.FindViewById<ImageView>(Resource.Id.row_state); arrow.SetImageDrawable(next.NewDrawable(row.Resources));
        arrow.ImageTintList=row.FindViewById<TextView>(Resource.Id.row_detail).TextColors; arrow.Visibility=ViewStates.Visible;
        return row;
    }
    private View Create(Action open)
    {
        var row=FolderRow.Create(column,open); row.SetMinimumHeight(row.Resources.GetDimensionPixelSize(Resource.Dimension.folder_row_height)); return row;
    }
}

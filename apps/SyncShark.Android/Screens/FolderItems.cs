using System;
using System.Collections.Generic;
using System.Linq;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Host.Presentation;
using PathNames = SyncShark.Core.Contracts.PathNames;
using Line = (string Path, SyncShark.Cli.Shared.Api.FolderChild? Child, int Depth, bool Opens, Android.Views.View? Own);

namespace SyncShark.Android.Screens;

/// <summary>Paints a folder page as one list: the path with its signs and the hint, the folder on screen with its own tick, its folders one step to the right, then why there are none yet, and last a row of the page's own.</summary>
internal sealed class FolderItems
{
    private readonly ListView list;
    private readonly LinearLayout below;
    private readonly View? last;
    private readonly FolderLines lines;
    private readonly Action<string> open;
    private readonly Drawable.ConstantState folder, next; // one picture each, however many rows show it
    // The rows by which the user came to the folder on screen: they say what is known about it and the folders above it. Such a mark is as old as the listing its row is from, whatever is read in the folder itself; a newer listing gives a new one when the folder is opened from it.
    private readonly Dictionary<string,FolderChild> opened=new();
    // What the page last gave; a row reads it when it comes on screen.
    private (string Path,string Title,bool Searching,bool Empty,Func<string,FolderChild,Action,FolderRow>? Model,Action Changed) page=("","",false,true,null,()=>{});
    private (bool Reading,string? Failed,string? Query,bool Empty) said;
    /// <summary>Fills the list of a folder page; <paramref name="last"/> stands below everything else.</summary>
    internal FolderItems(View root,Action<string> open,Func<ViewGroup,View>? last=null) {
        var ui=root.Context!; this.open=open; list=root.FindViewById<ListView>(Resource.Id.folder_children)!;
        below=(LinearLayout)LayoutInflater.From(ui)!.Inflate(Resource.Layout.folder_below,list,false)!; this.last=last?.Invoke(list);
        // The path, its signs and the hint. A list also finds the views of its head that are scrolled away.
        var head=root.FindViewById(Resource.Id.folder_head)!; ((ViewGroup)head.Parent!).RemoveView(head); list.AddHeaderView(head,null,false);
        folder=ActivityIcon.Sign(ui,GlyphPaths.For(FileGroup.Folders)).GetConstantState()!;
        var arrow=ActivityIcon.Sign(ui,GlyphPaths.Next); arrow.AutoMirrored=true; next=arrow.GetConstantState()!;
        lines=new(list,Create,Bind);
    }
    /// <summary>Shows the folder at <paramref name="path"/> and its folders; a search result has its path as its name.</summary>
    internal void Update(string path,string title,(FolderChild Child,string Path)[] entries,bool searching,Func<string,FolderChild,Action,FolderRow>? model,Action changed)
    {
        bool moved=path!=page.Path; page=(path,title,searching,entries is [],model,changed);
        foreach(var left in opened.Keys.Where(key=>!PathNames.IsSelfOrUnderKey(path,key)).ToArray()) opened.Remove(left);
        lines.Update([(path,opened.GetValueOrDefault(path) ?? new FolderChild(title,true),0,false,null),..entries.Select(e=>(Line)(e.Path,e.Child,1,true,null)),
            ..new[]{below,last}.OfType<View>().Select(own=>(Line)("",null,0,false,own))]);
        if(!moved) return;
        // Another folder starts at its top, with its path and the hint. A place set in the list does not do it: without touch Android passes over the head,
        // and when the lines change again before the next layout it goes back to the old place. With its lines set anew the list has none. The focus stays with the list meanwhile.
        if(list.HasFocus) list.RequestFocus();
        list.Adapter=lines;
    }
    /// <summary>Says below the rows that they are still read, why some or all are missing, with Retry, or that there are none. Call it after <c>Update</c>.</summary>
    internal void Say(bool reading,string? failed,string query,Action retry)
    {
        var now=(reading,failed,query,page.Empty); if(now==said) return; // a tick leaves the line and its button alone
        said=now; below.RemoveAllViews(); var ui=below.Context!;
        if(reading) below.AddView(InlineFolderLoad.Loading(ui));
        else if(failed!=null) below.AddView(InlineFolderLoad.Failed(ui,failed,retry));
        else if(page.Empty && query.Length!=0) below.AddView(new TextView(ui){Text=ClientText.Format(ClientKey.FilesNoResults,query)});
        else if(page.Empty) EmptyState.Show(below,ui.GetString(Resource.String.editor_empty),ui.GetString(Resource.String.editor_empty_files));
    }
    private void Bind(View row,Line line)
    {
        var (path,child)=(line.Path,line.Child!);
        FolderRow.Bind(row,!line.Opens ? page.Title : page.Searching ? path : child.Name,page.Model?.Invoke(path,child,page.Changed),folder.NewDrawable(row.Resources),()=>{ opened[path]=child; open(path); });
    }
    private View Create(ViewGroup parent,bool opens)
    {
        var row=FolderRow.Create(parent,opens); var ui=row.Context!; row.SetMinimumHeight(ui.Resources!.GetDimensionPixelSize(Resource.Dimension.folder_row_height));
        if(opens) {
            row.SetPaddingRelative(row.PaddingStart+ui.Resources.GetDimensionPixelSize(Resource.Dimension.folder_indent),row.PaddingTop,row.PaddingEnd,row.PaddingBottom);
            var arrow=row.FindViewById<ImageView>(Resource.Id.row_state)!; arrow.SetImageDrawable(next.NewDrawable(row.Resources));
            arrow.ImageTintList=row.FindViewById<TextView>(Resource.Id.row_detail)!.TextColors; arrow.Visibility=ViewStates.Visible;
            return row;
        }
        row.FindViewById<TextView>(Resource.Id.row_title)!.SetTextAppearance(Resource.Style.RowTitle);
        // Only the lower side of the frame stays inside the row.
        int line=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_outline_width); var frame=new GradientDrawable();
        frame.SetStroke(line,new global::Android.Graphics.Color(MaterialColors.GetColor(ui,Resource.Attribute.colorOutlineVariant,nameof(FolderItems))));
        row.Background=new InsetDrawable(frame,-line,-line,-line,0);
        // Android gave the row the insets of its background as padding.
        int side=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter); row.SetPadding(side,0,side,0);
        return row;
    }
}

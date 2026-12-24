using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.CheckBox;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>A folder name opens the row; the separate trailing control changes the draft only.</summary>
internal sealed record FolderRow(string Detail, bool? Tick, bool Broken, Action Toggle)
{
    private sealed class TickBox(global::Android.Content.Context context):MaterialCheckBox(context) { internal Action Toggle; internal Func<bool> Mark; }
    internal static View Create(ViewGroup parent,Action open) {
        var row=ListRow.Create(parent);
        if(open!=null) {row.Click+=(_,_)=>open(); row.FindViewById(Resource.Id.row_detail).Click+=(_,_)=>open();}
        // A state can take two short lines, one for each side.
        var detail=row.FindViewById<TextView>(Resource.Id.row_detail); detail.SetMaxLines(int.MaxValue); detail.Ellipsize=null;
        var check=new TickBox(row.Context);
        int target=row.Resources.GetDimensionPixelSize(Resource.Dimension.touch_target);
        ListRow.Trailing(row).AddView(check,target,target);
        check.Click+=(_,_)=>check.Toggle?.Invoke();
        return row;
    }
    /// <summary>Keeps how a row is bound, for ticks and for the marks that arrive after its list. The bind answers whether the row's folder list is still the current one.</summary>
    internal static void OnMark(View row,Func<bool> bind) => ((TickBox)ListRow.Trailing(row).GetChildAt(0)).Mark=bind;
    /// <summary>Binds every row below a view again; the views themselves stay. False when a row comes from a folder list that has been dropped since.</summary>
    internal static bool Mark(View view) {
        if(view is TickBox box) return box.Mark?.Invoke()!=false;
        bool current=true;
        if(view is ViewGroup group) for(int i=0;i<group.ChildCount;i++) current&=Mark(group.GetChildAt(i));
        return current;
    }
    internal static void Bind(View row,string name,FolderRow model,global::Android.Graphics.Drawables.Drawable leading=null) {
        ListRow.Bind(row,leading ?? ActivityIcon.Sign(row.Context,GlyphPaths.For(FileGroup.Folders)),name,model?.Detail);
        var detail=row.FindViewById<TextView>(Resource.Id.row_detail);
        var icon=model?.Broken==true ? row.Context.GetDrawable(Resource.Drawable.ic_broken_sync).Mutate() : null;
        icon?.SetBounds(0,0,detail.LineHeight,detail.LineHeight); icon?.SetTintList(detail.TextColors);
        detail.SetCompoundDrawablesRelative(icon,null,null,null);
        detail.CompoundDrawablePadding=row.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        detail.TooltipText=icon==null?null:ClientText.Get(ClientKey.FolderBroken);
        detail.ContentDescription=icon==null?null:string.Join(", ",model.Detail,detail.TooltipText);
        var check=(TickBox)ListRow.Trailing(row).GetChildAt(0);check.Toggle=model?.Toggle;
        check.Visibility=model==null?ViewStates.Gone:ViewStates.Visible;
        if(model==null)return;
        check.CheckedState=model.Tick==null?MaterialCheckBox.StateIndeterminate:model.Tick.Value?MaterialCheckBox.StateChecked:MaterialCheckBox.StateUnchecked;
        check.ContentDescription=string.Join(", ",name,model.Detail);check.Enabled=model.Toggle!=null;
    }
}

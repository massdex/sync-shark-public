using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.CheckBox;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>A folder name opens the row; the separate trailing control changes the draft only.</summary>
internal sealed record FolderRow(string? Detail, bool? Tick, bool Broken, Action? Toggle)
{
    private sealed class TickBox(global::Android.Content.Context context):MaterialCheckBox(context) { internal Action? Toggle, Open, Hold, Mark; }
    /// <summary>One row. A list uses it for one line after the other, so each tap does what the row was last bound to.</summary>
    internal static View Create(ViewGroup parent,bool opens) {
        var row=ListRow.Create(parent);
        // A state can take two short lines, one for each side.
        var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!; detail.SetMaxLines(int.MaxValue); detail.Ellipsize=null;
        var check=new TickBox(row.Context!);
        int target=row.Resources!.GetDimensionPixelSize(Resource.Dimension.touch_target);
        ListRow.Trailing(row).AddView(check,target,target);
        check.Click+=(_,_)=>check.Toggle?.Invoke();
        if(opens) {row.Click+=(_,_)=>check.Open?.Invoke(); detail.Click+=(_,_)=>check.Open?.Invoke();}
        row.LongClick+=(_,e)=>{e.Handled=check.Hold!=null;check.Hold?.Invoke();};
        return row;
    }
    /// <summary>Keeps how a row is bound, for ticks and for the marks that arrive after its list.</summary>
    internal static void OnMark(View row,Action bind) => ((TickBox)ListRow.Trailing(row).GetChildAt(0)!).Mark=bind;
    /// <summary>Binds every row below a view again; the views themselves stay.</summary>
    internal static void Mark(View view) {
        if(view is TickBox box) box.Mark?.Invoke();
        else if(view is ViewGroup group) for(int i=0;i<group.ChildCount;i++) Mark(group.GetChildAt(i)!);
    }
    internal static void Bind(View row,string name,FolderRow? model,global::Android.Graphics.Drawables.Drawable? leading=null,Action? open=null,Action? hold=null) {
        var ui=row.Context!;
        ListRow.Bind(row,leading ?? ActivityIcon.Sign(ui,GlyphPaths.For(FileGroup.Folders)),name,model?.Detail);
        var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!;
        var icon=model?.Broken==true ? ui.GetDrawable(Resource.Drawable.ic_broken_sync)!.Mutate() : null;
        icon?.SetBounds(0,0,detail.LineHeight,detail.LineHeight); icon?.SetTintList(detail.TextColors);
        detail.SetCompoundDrawablesRelative(icon,null,null,null);
        detail.CompoundDrawablePadding=row.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        detail.TooltipText=icon==null?null:ClientText.Get(ClientKey.FolderBroken);
        detail.ContentDescription=icon==null?null:string.Join(", ",model?.Detail,detail.TooltipText);
        var check=(TickBox)ListRow.Trailing(row).GetChildAt(0)!;check.Toggle=model?.Toggle;check.Open=open;check.Hold=hold;row.LongClickable=hold!=null;
        check.Visibility=model==null?ViewStates.Gone:ViewStates.Visible;
        if(model==null)return;
        check.CheckedState=model.Tick==null?MaterialCheckBox.StateIndeterminate:model.Tick.Value?MaterialCheckBox.StateChecked:MaterialCheckBox.StateUnchecked;
        check.ContentDescription=string.Join(", ",name,model.Detail);check.Enabled=model.Toggle!=null;
    }
}

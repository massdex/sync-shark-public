using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.CheckBox;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>A folder name opens the row; the separate trailing control changes the draft only.</summary>
internal sealed record FolderRow(string Detail, bool? Tick, bool Broken, Action Toggle)
{
    private sealed class TickBox(global::Android.Content.Context context):MaterialCheckBox(context) { internal Action Toggle; }
    internal static View Create(ViewGroup parent,Action open) {
        var row=ListRow.Create(parent);
        if(open!=null) {row.Click+=(_,_)=>open(); row.FindViewById(Resource.Id.row_detail).Click+=(_,_)=>open();}
        var check=new TickBox(row.Context);
        int target=row.Resources.GetDimensionPixelSize(Resource.Dimension.touch_target);
        ListRow.Trailing(row).AddView(check,target,target);
        check.Click+=(_,_)=>check.Toggle?.Invoke();
        return row;
    }
    internal static void Bind(View row,string name,FolderRow model,global::Android.Graphics.Drawables.Drawable leading=null) {
        ListRow.Bind(row,leading ?? row.Context.GetDrawable(Resource.Drawable.ic_pairs),name,model?.Detail);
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

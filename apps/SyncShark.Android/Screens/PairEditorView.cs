using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Tabs;
using Google.Android.Material.TextField;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns the editor's tab strip, scrolling form and fixed action row.</summary>
internal sealed class PairEditorView(ScreenActivity ui)
{
    internal LinearLayout Fields { get; private set; }
    internal ScrollView Scroll { get; private set; }
    internal int Section { get; set; }

    internal void Show(string title, bool settings, Action render, Action save, Action discard)
    {
        ui.StartPage(title,false);
        var root = ui.LayoutInflater.Inflate(Resource.Layout.editor_surface,ui.Page,false);
        ui.Page.AddView(root);
        Fields = root.FindViewById<LinearLayout>(Resource.Id.editor_fields);
        Scroll = root.FindViewById<ScrollView>(Resource.Id.editor_scroll);
        var tabs = root.FindViewById<TabLayout>(Resource.Id.editor_tabs);
        tabs.AddTab(tabs.NewTab().SetText(ClientText.Get(ClientKey.FolderTab)));
        tabs.AddTab(tabs.NewTab().SetText(ClientText.Get(ClientKey.Exclusions)));
        if (settings) tabs.AddTab(tabs.NewTab().SetText(ClientText.Get(ClientKey.SettingsPage)));
        var selected = tabs.GetTabAt(Section) ?? tabs.GetTabAt(0);
        Section=selected.Position; selected.Select();
        tabs.TabSelected += (_,e)=>{Section=e.Tab.Position; Fields.RemoveAllViews(); render(); Scroll.ScrollTo(0,0);};
        root.FindViewById<Button>(Resource.Id.save_pair).Click+=(_,_)=>save();
        var secondary = root.FindViewById<Button>(Resource.Id.discard_pair);
        secondary.Text=ClientText.Get(ClientKey.DiscardRules); secondary.Click+=(_,_)=>discard();
        render();
    }

    internal void RestorePosition(int position)
    {
        var target=Scroll; target.Post(()=>target.ScrollTo(0,position));
    }
    internal EditText Field(string label,string value,bool single,bool editable,Action<string> changed)
    {
        var field=EditorInput.Add(ui,Fields,label,value,single); field.Enabled=editable;
        field.TextChanged+=(_,_)=>{field.Error=null;changed(field.Text);}; return field;
    }

    internal View Row(string title,string detail,Action action,bool folder=true)
    {
        var row=ui.LayoutInflater.Inflate(Resource.Layout.choice_row,Fields,false);
        var caption=row.FindViewById<TextView>(Resource.Id.row_title);
        caption.Text=title;
        if(folder) {
            caption.SetCompoundDrawablesRelativeWithIntrinsicBounds(Resource.Drawable.ic_pairs,0,0,0);
            caption.CompoundDrawableTintList=caption.TextColors;
            caption.CompoundDrawablePadding=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        }
        row.FindViewById<TextView>(Resource.Id.row_detail).Text=detail;
        row.Click+=(_,_)=>action(); Fields.AddView(row); return row;
    }

    internal void Button(string label,Action action)
    {
        var button=new MaterialButton(ui){Text=label}; Fields.AddView(button); button.Click+=(_,_)=>action();
    }
}

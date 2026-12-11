using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Tabs;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns the editor's tab strip, scrolling form and header actions.</summary>
internal sealed class PairEditorView(ScreenActivity ui)
{
    internal LinearLayout Fields { get; private set; }
    internal ScrollView Scroll { get; private set; }
    internal int Section { get; set; }

    internal void CloseHeader() {
        var bar=ui.FindViewById<ViewGroup>(Resource.Id.screen_bar);
        if(bar.FindViewById(Resource.Id.editor_actions) is {} actions) bar.RemoveView(actions);
        ui.SupportActionBar.SetHomeAsUpIndicator(0);
        ui.SupportActionBar.SetHomeActionContentDescription(0);
    }
    internal void Show(string title, bool settings, Action render, Action save)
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
        ConnectPager(root,tabs,render);
        if(ui is PairActivity) {
            CloseHeader();
            ui.SupportActionBar.SetHomeAsUpIndicator(Resource.Drawable.ic_folder_close);
            ui.SupportActionBar.SetHomeActionContentDescription(Resource.String.close);
            var bar=ui.FindViewById<ViewGroup>(Resource.Id.screen_bar);
            var actions=ui.LayoutInflater.Inflate(Resource.Layout.editor_save,bar,false); bar.AddView(actions);
            var saveButton=actions.FindViewById<ImageButton>(Resource.Id.save_pair);
            saveButton.SetImageDrawable(ActivityIcon.Draw(ui,null,default,GlyphPaths.Save,Resource.Dimension.shell_icon_size));
            saveButton.Click+=(_,_)=>save();
            var discard=actions.FindViewById<ImageButton>(Resource.Id.discard_pair);
            discard.SetImageDrawable(ActivityIcon.Draw(ui,null,default,GlyphPaths.Discard,Resource.Dimension.shell_icon_size));
            discard.ContentDescription=discard.TooltipText=ClientText.Get("DiscardRules");
            discard.Click+=(_,_)=>ui.Finish();
        }
        render();
    }

    private void ConnectPager(View root,TabLayout tabs,Action render)
    {
        var positions = new (int top,int field,int cursor)[tabs.TabCount];
        var pager = new NavigationPager(root.FindViewById<FrameLayout>(Resource.Id.editor_frame),Scroll,tabs.TabCount,Section,
            i=>tabs.GetTabAt(i).Select(),()=>true);
        tabs.TabSelected += (_,e)=>{
            int next=e.Tab.Position; if (next==Section) return;
            var old = ui.CurrentFocus as EditText;
            positions[Section]=(Scroll.ScrollY,old == null ? 0 : Fields.GetFocusables(FocusSearchDirection.Forward).IndexOf(old)+1,old?.SelectionStart ?? 0);
            Section=next; Fields.RemoveAllViews(); render();
            var at=positions[next];
            if (at.field>0 && Fields.GetFocusables(FocusSearchDirection.Forward) is {} order && at.field<=order.Count && order[at.field-1] is EditText field) {
                field.RequestFocus(); field.SetSelection(Math.Clamp(at.cursor,Index.Start.Value,field.Text.Length));
            }
            RestorePosition(at.top); if (pager.CurrentItem!=next) pager.SetCurrentItem(next,false);
        };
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

    internal View Row(string title,string detail,global::Android.Graphics.Drawables.Drawable icon,Action action=null)
    {
        var row=ListRow.Create(Fields);
        ListRow.Bind(row,icon,title,detail);
        row.FindViewById<TextView>(Resource.Id.row_detail).Ellipsize=global::Android.Text.TextUtils.TruncateAt.Middle;
        if(action!=null) row.Click+=(_,_)=>action();
        Fields.AddView(row); return row;
    }

    internal void Button(string label,Action action)
    {
        var button=new MaterialButton(ui){Text=label}; Fields.AddView(button); button.Click+=(_,_)=>action();
    }
}

using System;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Tabs;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns the editor's tab strip, scrolling form and its cards.</summary>
internal sealed class PairEditorView(ScreenActivity ui,LinearLayout? fields = null)
{
    // Show sets both from the layout before anything is put on the page.
    internal LinearLayout Fields { get; private set; } = fields!;
    internal ScrollView Scroll { get; private set; } = null!;
    internal int Section { get; set; }

    internal void CloseHeader() {
        var bar = ui.SupportActionBar!;
        bar.SetHomeAsUpIndicator(0);
        bar.SetHomeActionContentDescription(0);
    }
    internal void Show(string title, bool settings, Action render)
    {
        ui.StartPage(title,false);
        var root = ui.LayoutInflater.Inflate(Resource.Layout.editor_surface,ui.Page,false)!;
        ui.Page.AddView(root);
        Fields = root.FindViewById<LinearLayout>(Resource.Id.editor_fields)!;
        Scroll = root.FindViewById<ScrollView>(Resource.Id.editor_scroll)!;
        var tabs = root.FindViewById<TabLayout>(Resource.Id.editor_tabs)!;
        tabs.AddTab(tabs.NewTab().SetText(ClientText.Get(ClientKey.FolderTab)));
        tabs.AddTab(tabs.NewTab().SetText(ClientText.Get(ClientKey.Exclusions)));
        if (settings) tabs.AddTab(tabs.NewTab().SetText(ClientText.Get(ClientKey.SettingsPage)));
        var selected = tabs.GetTabAt(Section) ?? tabs.GetTabAt(0)!;
        Section=selected.Position; selected.Select();
        ConnectPager(root,tabs,render);
        if(ui is PairActivity) {
            var bar = ui.SupportActionBar!;
            bar.SetHomeAsUpIndicator(Resource.Drawable.ic_folder_close);
            bar.SetHomeActionContentDescription(Resource.String.close);
        }
        render();
    }

    /// <summary>One sign that can be tapped, with its name on a long press.</summary>
    internal static ImageButton Sign(ScreenActivity ui,ViewGroup parent,string glyph,string label,Action<View>? tap)
    {
        var button=new ImageButton(ui,null,0,Resource.Style.ShellIconAction);
        button.SetImageDrawable(ActivityIcon.Sign(ui,glyph)); button.ContentDescription=button.TooltipText=label;
        if(tap!=null) button.Click+=(_,_)=>tap(button);
        int target=ui.Resources!.GetDimensionPixelSize(Resource.Dimension.touch_target); parent.AddView(button,target,target);
        return button;
    }

    /// <summary>A card with its title; gives its body. The caller adds the card itself.</summary>
    internal LinearLayout Card(string title,out ViewGroup card)
    {
        card=(ViewGroup)ui.LayoutInflater.Inflate(Resource.Layout.card,Fields,false)!;
        card.FindViewById<TextView>(Resource.Id.card_title)!.Text=title;
        return card.FindViewById<LinearLayout>(Resource.Id.card_body)!;
    }
    /// <summary>The same, at the end of the page.</summary>
    internal LinearLayout Card(string title) { var body=Card(title,out var card); Fields.AddView(card); return body; }

    private void ConnectPager(View root,TabLayout tabs,Action render)
    {
        var positions = new (int top,int field,int cursor)[tabs.TabCount];
        var pager = new NavigationPager(root.FindViewById<FrameLayout>(Resource.Id.editor_frame)!,Scroll,tabs.TabCount,Section,
            i=>tabs.GetTabAt(i)!.Select(),()=>true);
        tabs.TabSelected += (_,e)=>{
            int next=e.Tab!.Position; if (next==Section) return;
            var old = ui.CurrentFocus as EditText;
            positions[Section]=(Scroll.ScrollY,old == null ? 0 : Fields.GetFocusables(FocusSearchDirection.Forward)!.IndexOf(old)+1,old?.SelectionStart ?? 0);
            Section=next; Fields.RemoveAllViews(); render();
            var at=positions[next];
            if (at.field>0 && Fields.GetFocusables(FocusSearchDirection.Forward) is {} order && at.field<=order.Count && order[at.field-1] is EditText field) {
                field.RequestFocus(); field.SetSelection(Math.Clamp(at.cursor,Index.Start.Value,field.Text!.Length));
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
        field.TextChanged+=(_,_)=>{field.Error=null;changed(field.Text!);}; return field;
    }

    internal Button Button(string label,Action action)
    {
        var button=new MaterialButton(ui){Text=label}; Fields.AddView(button); button.Click+=(_,_)=>action(); return button;
    }
}

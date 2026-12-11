using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The shared list row with Activity's pair, metadata and overflow slots.</summary>
internal sealed class ActivityRows(Main ui, HistoryPage history, Action<ActivityEntry> detail) : BaseAdapter<ActivityEntry>
{
    private ActivityEntry[] items=[];
    public override int Count=>items.Length;
    public override ActivityEntry this[int position]=>items[position];
    public override long GetItemId(int position)=>position;
    internal void Update(ListView list,IReadOnlyList<ActivityEntry> rows)
    {
        if(items.SequenceEqual(rows)) return;
        var first=list.FirstVisiblePosition;var top=list.GetChildAt(0)?.Top??0;
        var anchor=first>=0 && first<items.Length?items[first]:null;
        items=rows.ToArray();NotifyDataSetChanged();
        if(anchor!=null){int index=Array.FindIndex(items,r=>r.Key==anchor.Key);list.SetSelectionFromTop(index<0?first:index,top);}
    }
    // ListView virtualizes the history; each recycled slot reconciles just its displayed row.
    private sealed class Slot(StableRows<(string,string,long),ActivityEntry> rows) : Java.Lang.Object
    { internal readonly StableRows<(string,string,long),ActivityEntry> Rows=rows; }
    public override View GetView(int position,View recycled,ViewGroup parent)
    {
        var column=recycled as LinearLayout ?? new LinearLayout(ui){Orientation=Orientation.Vertical};
        if(column.Tag is not Slot slot) {
            var row=Create(column);column.Tag=slot=new(new(column,e=>e.Key,_=>row,Bind));
        }
        slot.Rows.Update([items[position]]);return column;
    }
    private View Create(ViewGroup column)
    {
        var row=ListRow.Create(column);
        var title=row.FindViewById<TextView>(Resource.Id.row_title);
        title.SetSingleLine(); title.Ellipsize=global::Android.Text.TextUtils.TruncateAt.End;
        ui.LayoutInflater.Inflate(Resource.Layout.activity_pair,(ViewGroup)title.Parent,true);
        var slot=ListRow.Trailing(row); ui.LayoutInflater.Inflate(Resource.Layout.activity_row,slot,true);
        var menu=row.FindViewById(Resource.Id.activity_menu);
        row.Click+=(_,_)=>detail(((Bound)row.Tag).Entry);
        menu.Click+=(_,_)=>Menu(menu,((Bound)row.Tag).Entry);
        return row;
    }
    private sealed class Bound(ActivityEntry entry) : Java.Lang.Object { internal readonly ActivityEntry Entry=entry; }
    private void Bind(View row,ActivityEntry entry)
    {
        row.Tag=new Bound(entry); var (line,run,pair)=entry;
        var mark=RunLineText.Mark(run);
        var icon=mark != null ? Resource.Drawable.shark_fin : RunLineText.Icon(line) switch {
            "folder"=>Icon(FileGroup.Folders), "file"=>Icon(FileTypes.FromExtension(Path.GetExtension(line.Event.Path))), _=>Resource.Drawable.ic_activity };
        ListRow.Bind(row,icon,RunLineText.Title(line,run),RunLineText.Subtitle(line,run,ui.GetString(Resource.String.editor_phone),ui.GetString(Resource.String.editor_bin)));
        row.FindViewById<TextView>(Resource.Id.activity_pair).Text=pair;
        row.FindViewById<TextView>(Resource.Id.row_time).Text=line.At?.LocalDateTime.ToShortTimeString();
        row.FindViewById<TextView>(Resource.Id.row_size).Text=RunLineText.Size(line);
        row.FindViewById(Resource.Id.row_completed).Visibility=RunEventText.IsCompletedEffect(line.Event)?ViewStates.Visible:ViewStates.Gone;
        var image=row.FindViewById<ImageView>(Resource.Id.row_icon);
        image.ImageTintList=mark is {} state ? ui.GetColorStateList(PairStateMapper.Tone(state) switch {
            StatusTone.Good=>Resource.Color.mark_watching, StatusTone.Working=>Resource.Color.mark_working,
            StatusTone.Waiting=>Resource.Color.mark_waiting, StatusTone.Attention=>Resource.Color.mark_attention,_=>Resource.Color.mark_neutral
        }) : row.FindViewById<TextView>(Resource.Id.row_detail).TextColors;
    }
    private void Menu(View anchor,ActivityEntry entry)
    {
        var popup=new PopupMenu(ui,anchor);
        if(entry.Line.IsPerFile && !string.IsNullOrEmpty(entry.Line.Event.Path)) Add(ClientText.Get(ClientKey.CopyRelativePath),()=>{
            var clipboard=(global::Android.Content.ClipboardManager)ui.GetSystemService(Context.ClipboardService);
            clipboard.PrimaryClip=ClipData.NewPlainText(ClientText.Get(ClientKey.RelativePath),entry.Line.Event.Path);
        });
        Add(ClientText.Get(ClientKey.OpenCurrentPair),()=>PairActivity.Open(ui,entry.Line.Pair));
        if(entry.Run!=null) Add(ClientText.Get(ClientKey.RunEvents),()=>history.DrillDown(entry.Line,entry.Run));
        popup.Show();
        void Add(string label,Action act) { var item=popup.Menu.Add(label); item.SetOnMenuItemClickListener(new MenuAction(act)); }
    }
    private sealed class MenuAction(Action act) : Java.Lang.Object, IMenuItemOnMenuItemClickListener
    { public bool OnMenuItemClick(IMenuItem item) { act(); return true; } }
    // Android fallback until the shared GlyphPaths.For(FileGroup) drawing ships.
    private static int Icon(FileGroup group) => group switch {
        FileGroup.Images or FileGroup.Video => Resource.Drawable.ic_media, FileGroup.Audio => Resource.Drawable.ic_audio,
        FileGroup.Spreadsheets => Resource.Drawable.ic_grid, FileGroup.CodeText => Resource.Drawable.ic_code,
        FileGroup.Folders or FileGroup.Archives => Resource.Drawable.ic_pairs, _ => Resource.Drawable.ic_file
    };
}

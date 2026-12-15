using System;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using Android.Views;
using Android.Widget;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The shared list row with Activity's pair, metadata and overflow slots.</summary>
internal sealed class ActivityRows(Main ui, HistoryPage history, Action<HistoryRow> detail) : BaseAdapter<HistoryRow>
{
    private IReadOnlyList<HistoryRow> items=[];
    public override int Count=>items.Count;
    public override HistoryRow this[int position]=>items[position];
    public override long GetItemId(int position)=>position;
    internal (int First, int Top) Update(ListView list, HistoryRow[] rows, ActivityRequest sent = null)
    {
        int first = list.FirstVisiblePosition, top = list.GetChildAt(0)?.Top ?? 0;
        int index = 0, offset = 0;
        if (items.Count == 0 && sent is { Action: ActivityRead.Newer, Prefix: null, Growth: null }) {
            var saved = history.memory.Reading;
            if (saved.First < sent.Anchor.Length) {
                var key = sent.Anchor[saved.First];
                index = Array.FindIndex(rows, row => Key(row) == (key.Pair, key.Log, key.RecordEnd));
                if (index >= 0) offset = saved.Top;
            }
        } else if (sent is { Action: not ActivityRead.Open } && (sent.Prefix != null || first > 0 || top < 0)) {
            var positions = rows.Select((row, i) => (Key(row), i)).ToDictionary(x => x.Item1, x => x.i);
            index = -1;
            for (int i = first; i < items.Count && i <= list.LastVisiblePosition; i++) {
                if (!positions.TryGetValue(Key(items[i]), out var match)) continue;
                index = match;
                offset = list.GetChildAt(i - first).Top;
                break;
            }
        }
        if (index < 0) index = sent is { Action: ActivityRead.Newer, Prefix: not null } ? rows.Length - 1 : 0;
        items = rows;
        NotifyDataSetChanged();
        index = Math.Max(0, index);
        list.SetSelectionFromTop(index, offset);
        return (index, offset);
    }
    private static (string,string,long) Key(HistoryRow r)=>(r.Line.Pair,r.Line.Log,r.Line.Sequence);
    // ListView virtualizes the history; each recycled slot reconciles just its displayed row.
    private sealed class Slot(StableRows<(string,string,long),HistoryRow> rows) : Java.Lang.Object
    { internal readonly StableRows<(string,string,long),HistoryRow> Rows=rows; }
    public override View GetView(int position,View recycled,ViewGroup parent)
    {
        var column=recycled as LinearLayout ?? new LinearLayout(ui){Orientation=Orientation.Vertical};
        if(column.Tag is not Slot slot) {
            var row=Create(column);column.Tag=slot=new(new(column,Key,_=>row,Bind));
        }
        slot.Rows.Update([items[position]]);return column;
    }
    private View Create(ViewGroup column)
    {
        var row=ListRow.Create(column);
        var icon=row.FindViewById<ImageView>(Resource.Id.row_icon);
        var layout=icon.LayoutParameters;
        layout.Width=layout.Height=ui.Resources.GetDimensionPixelSize(Resource.Dimension.activity_icon_size);
        icon.LayoutParameters=layout;
        var title=row.FindViewById<TextView>(Resource.Id.row_title);
        title.SetTextAppearance(Resource.Style.ActivityTitle);
        var operation=row.FindViewById<TextView>(Resource.Id.row_detail);
        operation.SetTextAppearance(Resource.Style.ActivityOperation);
        operation.SetMaxLines(int.MaxValue); operation.Ellipsize=null;
        ((LinearLayout.LayoutParams)operation.LayoutParameters).TopMargin=ui.Resources.GetDimensionPixelSize(Resource.Dimension.row_text_gap);
        title.SetSingleLine(); title.Ellipsize=global::Android.Text.TextUtils.TruncateAt.End;
        ui.LayoutInflater.Inflate(Resource.Layout.activity_pair,(ViewGroup)title.Parent,true);
        var slot=ListRow.Trailing(row); ui.LayoutInflater.Inflate(Resource.Layout.activity_row,slot,true);
        var menu=row.FindViewById(Resource.Id.activity_menu);
        row.Click+=(_,_)=>detail(((Bound)row.Tag).Entry);
        menu.Click+=(_,_)=>Menu(menu,((Bound)row.Tag).Entry);
        return row;
    }
    private sealed class Bound(HistoryRow entry) : Java.Lang.Object { internal readonly HistoryRow Entry=entry; }
    private void Bind(View row,HistoryRow entry)
    {
        row.Tag=new Bound(entry); var (line,run,pair)=entry;
        var mark=RunLineText.Mark(run);
        ListRow.Bind(row,0,RunLineText.Title(line,run),RunLineText.Subtitle(line,run,DeviceWords.Device,DeviceWords.Bin));
        row.FindViewById<TextView>(Resource.Id.activity_pair).Text=pair;
        row.FindViewById<TextView>(Resource.Id.row_time).Text=line.At?.LocalDateTime.ToShortTimeString();
        row.FindViewById<TextView>(Resource.Id.row_size).Text=RunLineText.Size(line);
        row.FindViewById(Resource.Id.row_completed).Visibility=RunEventText.IsCompletedEffect(line.Event)?ViewStates.Visible:ViewStates.Invisible;
        var image=row.FindViewById<ImageView>(Resource.Id.row_icon);
        image.ImageTintList=null;
        image.SetImageDrawable(ActivityIcon.Draw(ui,mark,ui.Appearance.Badges,mark==null?ActivityIcon.ItemPath(line):null));
    }
    private void Menu(View anchor,HistoryRow entry)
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
}

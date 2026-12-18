using System;
using System.Linq;
using Android.Content;
using Android.Views;
using Android.Widget;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The shared list row with Activity's pair, metadata and overflow slots.</summary>
internal sealed class ActivityRows(Main ui, HistoryPage history, Action<HistoryRow> detail) : ActivityTable<HistoryRow,(bool,string,string,long)>(ui,detail)
{
    internal (int First, int Top) Update(ListView list, HistoryRow[] rows, ActivityRequest sent = null)
    {
        int first = list.FirstVisiblePosition, top = list.GetChildAt(0)?.Top ?? 0;
        if(sent?.Action==ActivityRead.Progress && items.Count==rows.Length && items.Select(r=>(Key(r),r.PairName)).SequenceEqual(rows.Select(r=>(Key(r),r.PairName)))) {
            for(int i=Math.Max(0,first);i<=list.LastVisiblePosition && i<rows.Length;i++)
                if(rows[i].Line.IsWorking && items[i].Line!=rows[i].Line && list.GetChildAt(i-first) is {} view) Metadata(view,rows[i].Line);
            items=rows; return (first,top);
        }
        int index = 0, offset = 0;
        if (items.Count == 0 && sent is { Action: ActivityRead.Newer, Prefix: null, Growth: null, Anchor: not null }) {
            var saved = history.memory.Reading;
            if (saved.First >= 0 && saved.First < sent.Anchor.Length) {
                var key = sent.Anchor[saved.First];
                index = Array.FindIndex(rows, row => Key(row) == (false,key.Pair, key.Log, key.RecordEnd));
                if (index >= 0) offset = saved.Top;
            }
        } else if (sent is { Action: not ActivityRead.Open } && (sent.Prefix != null || first > 0 || top < 0)) {
            var positions = rows.Select((row, i) => (Key(row), i)).ToDictionary(x => x.Item1, x => x.i);
            index = -1;
            for (int i = Math.Max(first,0); i < items.Count && i <= list.LastVisiblePosition; i++) {
                if (!positions.TryGetValue(Key(items[i]), out var match)) continue;
                index = match;
                offset = list.GetChildAt(i - first)?.Top ?? 0;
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
    protected override (bool,string,string,long) Key(HistoryRow r)=>r.Line.DisplayKey;
    protected override void Bind(View row,HistoryRow entry)
    {
        var (line,run,pair)=entry;
        var mark=RunLineText.Mark(run);
        ListRow.Bind(row,0,RunLineText.Title(line,run),RunLineText.Subtitle(line,run,DeviceWords.Device,DeviceWords.Bin));
        row.FindViewById<TextView>(Resource.Id.activity_pair).Text=pair;
        Metadata(row,line);
        row.Clickable=!line.IsWorking;
        var image=row.FindViewById<ImageView>(Resource.Id.row_icon);
        image.ImageTintList=null;
        image.SetImageDrawable(ActivityIcon.Draw(ui,mark,ui.Appearance.Badges,mark==null?ActivityIcon.ItemPath(line):null));
    }
    internal static void Metadata(View row,RunLine line,bool home=false) {
        var live=line.IsWorking;
        var bar=row.FindViewById<ProgressBar>(Resource.Id.row_progress);
        bar.Visibility=live?ViewStates.Visible:ViewStates.Gone;
        bar.Indeterminate=live && line.Fraction==null;
        bar.Progress=(int)Math.Round((line.Fraction??0)*bar.Max);
        bar.ContentDescription=live?ClientText.Get(ClientKey.Working):null;
        var mark=row.FindViewById(Resource.Id.row_working);
        mark.Visibility=bar.Visibility; mark.ContentDescription=bar.ContentDescription;
        var time=row.FindViewById<TextView>(Resource.Id.row_time);
        time.Text=line.At?.LocalDateTime.ToShortTimeString(); time.Visibility=live?ViewStates.Gone:ViewStates.Visible;
        row.FindViewById<TextView>(Resource.Id.row_size).Text=RunLineText.Size(line);
        row.FindViewById(Resource.Id.row_completed).Visibility=live?ViewStates.Gone:RunEventText.IsCompletedEffect(line.Event)?ViewStates.Visible:ViewStates.Invisible;
        var menu=row.FindViewById(Resource.Id.activity_menu);
        menu.Clickable=!live && !home; menu.Visibility=menu.Clickable?ViewStates.Visible:ViewStates.Gone;
    }
    protected override void Menu(View anchor,HistoryRow entry)
    {
        var popup=ChoiceMenu.Popup(anchor);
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

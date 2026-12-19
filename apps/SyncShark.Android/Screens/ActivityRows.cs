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
    internal void Update(ListView list, HistoryRow[] rows, ActivityRequest sent = null)
    {
        int first = list.FirstVisiblePosition, top = list.GetChildAt(0)?.Top ?? 0;
        int index = 0, offset = 0;
        if(items.Count==rows.Length && items.Zip(rows).All(x=>x.First==x.Second || x.First.Line.IsWorking &&
            (x.First with {Line=x.First.Line with {BytesDone=x.Second.Line.BytesDone}})==x.Second)) {
            for(int i=first;i<=list.LastVisiblePosition && i<rows.Length;i++)
                if(items[i]!=rows[i] && list.GetChildAt(i-first) is ViewGroup slot) Metadata(slot.GetChildAt(0),rows[i]);
            items=rows;
            return;
        }
        if(items.Count==0 && history?.memory.Reading.First is {} key) {
            index=Array.FindIndex(rows,row=>Key(row)==key);
            if(index>=0) offset=history.memory.Reading.Top;
            history.memory.Reading.First=null;
        } else if (sent is { Action: not ActivityRead.Open } && (sent.Prefix != null || sent.Move!=null || first > 0 || top < 0)) {
            var positions = rows.Select((row, i) => (Key(row), i)).ToDictionary(x => x.Item1, x => x.i);
            index = -1;
            for (int i = first; i < items.Count && i <= list.LastVisiblePosition; i++) {
                if (!positions.TryGetValue(Key(items[i]), out var match)) continue;
                index = match;
                offset = list.GetChildAt(i - first).Top;
                break;
            }
        }
        if (index < 0) index = rows.Length != 0 && sent is { Action: ActivityRead.Newer, Prefix: not null } or {Move:<0} ? rows.Length - 1 : 0;
        items = rows;
        NotifyDataSetChanged();
        list.SetSelectionFromTop(index, offset);
    }
    protected override (bool,string,string,long) Key(HistoryRow r)=>r.Line.DisplayKey;
    protected override void Bind(View row,HistoryRow entry)
    {
        var (line,run,pair)=entry;
        var mark=RunLineText.Mark(run);
        ListRow.Bind(row,0,RunLineText.Title(line,run),RunLineText.Subtitle(line,run,DeviceWords.Device,DeviceWords.Bin));
        row.FindViewById<TextView>(Resource.Id.activity_pair).Text=pair;
        Metadata(row,entry);
        var image=row.FindViewById<ImageView>(Resource.Id.row_icon);
        image.ImageTintList=null;
        image.SetImageDrawable(ActivityIcon.Draw(ui,mark,ui.Appearance.Badges,mark==null?ActivityIcon.ItemPath(line):null));
    }
    internal static void Metadata(View row,HistoryRow entry) {
        var line=entry.Line;
        bool working=line.IsWorking;
        var size=RunLineText.Size(line);
        var bar=row.FindViewById<ProgressBar>(Resource.Id.row_progress);
        row.FindViewById<TextView>(Resource.Id.row_time).Text=line.At?.LocalDateTime.ToShortTimeString();
        row.FindViewById<TextView>(Resource.Id.row_size).Text=size;
        row.FindViewById(Resource.Id.row_completed).Visibility=working?ViewStates.Gone:RunEventText.IsCompletedEffect(line.Event)?ViewStates.Visible:ViewStates.Invisible;
        bar.Visibility=row.FindViewById(Resource.Id.row_working).Visibility=working?ViewStates.Visible:ViewStates.Gone;
        bar.Indeterminate=line.Fraction==null;
        bar.Progress=(int)((line.Fraction??0)*bar.Max);
        row.Clickable=!working;
        row.FindViewById(Resource.Id.activity_menu).Visibility=working?ViewStates.Gone:ViewStates.Visible;
        row.ContentDescription=string.Join(row.Context.GetString(Resource.String.row_separator),new[]{RunLineText.Title(line,entry.Run),
            RunLineText.Subtitle(line,entry.Run,DeviceWords.Device,DeviceWords.Bin),entry.PairName,size,working?ClientText.Get(ClientKey.Working):line.At?.LocalDateTime.ToShortTimeString()}.Where(x=>x!=null));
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

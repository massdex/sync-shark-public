using System;
using System.Linq;
using Android.Content;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Builds the native Activity list, what stands above it or in its place, and the selected row's detail sheet.</summary>
internal abstract class ActivityView
{
    protected ActivityRows adapter = null!;
    protected ListView list = null!;
    private Main ui = null!;
    private HistoryPage history = null!;
    private LinearLayout head = null!;
    private TextView day = null!;
    private View latest = null!;
    private View? nothing;
    private FrameLayout note = null!, content = null!;
    private (bool Reading,bool Unreadable,bool Retry)? noted;
    private (string Text,string? Action)? emptied;

    protected void Build(Main owner, HistoryPage queryState)
    {
        (ui,history)=(owner,queryState);
        ui.StartPage(ClientText.Get(ClientKey.ActivityTab),false);
        head=new LinearLayout(ui);
        head.SetGravity(GravityFlags.CenterVertical);
        head.AddView(day=ActivityRows.Heading(ui),new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1));
        latest=DetailSheet.Styled(ui,ClientText.Get(ClientKey.ActivityLatest),Resource.Attribute.materialButtonStyle);
        latest.Click+=(_,_)=>GoTo(null);
        head.AddView(latest,new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent) {MarginEnd=Px(ui,Resource.Dimension.shell_gutter)});
        ui.Page.AddView(head);
        note=new FrameLayout(ui);
        note.SetPadding(Px(ui,Resource.Dimension.shell_gutter),0,Px(ui,Resource.Dimension.shell_gutter),0);
        ui.Page.AddView(note);
        content=new FrameLayout(ui);
        ui.Page.AddView(content,new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,0,1));
        content.AddView(list=new ListView(ui));
        list.Adapter=adapter=new ActivityRows(ui,history,Detail);
        list.Scroll+=(_,_)=>ShowDay();
        ShowStatus(null,false,null);
    }
    private static int Px(Context ui,int dimension)=>ui.Resources!.GetDimensionPixelSize(dimension);
    private void GoTo(DateTime? last)
    {
        history.LastDay=last;
        history.Changed();
    }

    // The day of the first row in view stands above the list, and that of each further day in the list.
    private void ShowDay()
    {
        int first=list.FirstVisiblePosition;
        var name=adapter.Count==0 ? null : ActivityRows.DayName(ActivityRows.Date(adapter[first<adapter.Count ? first : adapter.Count-1]));
        if(day.Text!=(name ?? string.Empty)) day.Text=name;
    }

    protected void ShowStatus(ActivityPage? page,bool unreadable,Action? retry)
    {
        var showing=history.Showing();
        if(ui.Subtitle!=showing) ui.Subtitle=showing;
        bool older=history.LastDay!=null && !history.HasDetail;
        latest.Visibility=older ? ViewStates.Visible : ViewStates.Gone;
        ShowDay();
        head.Visibility=older || !string.IsNullOrEmpty(day.Text) ? ViewStates.Visible : ViewStates.Gone;
        var notes=(page==null,unreadable,retry!=null);
        if(noted!=notes) {
            noted=notes;
            note.RemoveAllViews();
            if(unreadable && retry!=null) note.AddView(InlineFolderLoad.Failed(ui,ClientText.Get(ClientKey.ActivityUnreadable),retry));
            else if(unreadable || page==null) note.AddView(new TextView(ui) {Text=ClientText.Get(unreadable ? ClientKey.ActivityUnreadable : ClientKey.ActivityReading)});
        }
        ShowNothing(!unreadable && page is {Rows.Length:0,OlderAvailable:false} ? page : null);
    }

    // Without a filter the list is empty because nothing happened; with one, because of the filter.
    private void ShowNothing(ActivityPage? page)
    {
        var earlier=page?.Next.PreviousDay;
        bool filtered=history.HasDetail || history.Filtered || history.LastDay!=null;
        (string Text,string? Action)? wanted=page==null ? null : filtered
            ? (ClientText.Get(ClientKey.ActivityNoMatch),history.HasDetail ? null : ClientText.Get(ClientKey.ClearFilters))
            : (ClientText.Get(ClientKey.EmptyFileChangesToday),earlier is {} last ? ClientText.Format(ClientKey.GoToDay,ActivityRows.DayText(last)) : null);
        if(emptied==wanted) return;
        emptied=wanted;
        if(nothing!=null) content.RemoveView(nothing);
        nothing=wanted is {} empty ? EmptyState.Show(content,empty.Text,null,empty.Action,filtered ? history.Clear : ()=>GoTo(earlier)) : null;
        list.Visibility=nothing==null ? ViewStates.Visible : ViewStates.Gone;
    }

    // One function: the same few answers about the row, whether it is a run, failed, was deleted and still has its pair, decide which facts and buttons the one sheet shows and in which order.
    private void Detail(HistoryRow row)
    {
        var (line,run,name)=row; var item=line.Event;
        var sheet=DetailSheet.Create(ui,ActivityRows.Title(row),out var body,out var actions,
            run==null && !ActivityRows.Waits(row) ? ActivityIcon.Item(ui,line,false) : null);
        var pair=history.Pairs.FirstOrDefault(p=>p.Definition.Id==line.Pair)?.Definition;
        var reason=RunEventText.Reason(item);
        Field(body,ClientText.Get(ClientKey.ActivityOutcome),run==null ? RunEventText.ActionText(item,DeviceWords.Device,DeviceWords.Bin) : RunLineText.Outcome(run));
        if(adapter.Began(row) is {} began) Paragraph(body,began);
        if(reason is {} failure) {
            Paragraph(body,RunEventText.Sentence(failure,item.Path));
            Paragraph(body,ClientText.Get(ClientKey.FailedThen),true);
        }
        bool deleted=RunEventText.IsCompletedEffect(item) && ActivityMatch.Tried(item)==nameof(ClientKey.FilterDelete);
        // Where the copy that went can still be found.
        if(deleted) Paragraph(body,item.Outcome==nameof(Side.Local) ? ClientText.Format(ClientKey.BinRecovery,DeviceWords.Device) : ClientText.Get(ClientKey.CheckDeletedFiles),true);
        Field(body,ClientText.Get(ClientKey.Pair),name);
        if(run!=null) {
            bool ended=run.Outcome is not (RunHistory.Running or RunHistory.Unexpected);
            if(ended) Field(body,ClientText.Get(ClientKey.RunTotals),RunLineText.Counts(run));
            Field(body,ClientText.Get(ClientKey.RunStarted),RunLineText.LocalTime(run.Start));
            if(ended) Field(body,ClientText.Get(ClientKey.RunEnded),RunLineText.LocalTime(line.At));
            Field(body,ClientText.Get(ClientKey.RunTrigger),RunLineText.Trigger(run));
            DetailSheet.Beside(actions,Opens());
        } else {
            Field(body,ClientText.Get(ClientKey.ActivityTime),RunLineText.LocalTime(line.At));
            Field(body,ClientText.Get(ClientKey.FilesSize),RunLineText.Size(line));
            if(ActivityMatch.Tried(item).Length!=0) {
                if(pair==null) Field(body,ClientText.Get(ClientKey.RelativePathTitle),item.Path);
                else if(deleted) Field(body,ClientText.Get(ClientKey.PreviousLocations),DevicePlace(ui,pair,item.Path)+"\n"+DropboxPlace(pair,item.Path));
                else Places(ui,body,pair,item.Path);
            } else Field(body,ClientText.Get(ClientKey.RelativePathTitle),item.Path);
            if(reason==null) Field(body,ClientText.Get(RunEventText.HasMovePaths(item) ? ClientKey.PreviousPath : ClientKey.ActivityDetails),item.Detail);
        }
        sheet.Show();

        MaterialButton Opens() {
            var events=DetailSheet.Styled(ui,ClientText.Get(ClientKey.RunEvents),Resource.Attribute.materialButtonStyle);
            events.Click+=(_,_)=>{ sheet.Dismiss(); history.DrillDown(line,run); };
            return events;
        }
    }

    /// <summary>One named fact of a sheet; nothing for a fact that is not known.</summary>
    internal static void Field(LinearLayout body,string label,string? value)
    {
        if(string.IsNullOrEmpty(value)) return;
        Paragraph(body,label,true);
        var fact=new TextView(body.Context) {Text=value};
        fact.SetTextAppearance(Resource.Style.RowLabel);
        fact.SetTextIsSelectable(true);
        body.AddView(fact);
    }
    internal static void Paragraph(LinearLayout body,string text,bool muted=false)
    {
        var line=new TextView(body.Context) {Text=text};
        line.SetTextAppearance(muted ? Resource.Style.RowText : Resource.Style.RowLabel);
        line.SetPadding(0,Px(body.Context!,Resource.Dimension.shell_card_pad),0,0);
        body.AddView(line);
    }
    /// <summary>Where an item of a pair stands on both sides.</summary>
    internal static void Places(Context ui,LinearLayout body,PairDef pair,string path)
    {
        Field(body,ClientText.Format(ClientKey.OnThisDevice,ui.GetString(Resource.String.phone)),DevicePlace(ui,pair,path));
        Field(body,ClientText.Get(ClientKey.InDropbox),DropboxPlace(pair,path));
    }
    internal static string DevicePlace(Context ui,PairDef pair,string path)
    {
        string full=PathNames.Child(pair.LocalRoot,path), shared=FolderAccess.SharedRoot+PathNames.PathSeparator;
        return full.StartsWith(shared,StringComparison.Ordinal) ? Steps(ui.GetString(Resource.String.picker_storage)+PathNames.PathSeparator+full[shared.Length..]) : full;
    }
    private static string DropboxPlace(PairDef pair,string path)=>Steps(PathNames.Child(pair.RemoteRoot,path));
    private static string Steps(string path)=>string.Join(" / ",path.Split(PathNames.PathSeparator,StringSplitOptions.RemoveEmptyEntries));
}

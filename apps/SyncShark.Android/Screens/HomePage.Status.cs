using System;
using System.Collections.Generic;
using System.Linq;
using ColorStateList = Android.Content.Res.ColorStateList;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Color;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using K = SyncShark.Core.Contracts.PairActivityKind;
using PairPhase = SyncShark.Core.Contracts.PairPhase;
using StatusIconStyle = SyncShark.Core.Contracts.StatusIconStyle;
using TextKey = SyncShark.Core.Contracts.TextKey;

namespace SyncShark.Android.Screens;

internal sealed partial class HomePage
{
    private global::Android.Graphics.Color Danger=>new(MaterialColors.GetColor(ui,Resource.Attribute.colorError,nameof(HomePage)));
    // One function: it builds the one status card from top to bottom, and sets once the views that every later state only fills.
    private void BuildStatus()
    {
        var card=SettingsCard.Card(ui,ui.GetString(Resource.String.home_sync_status));
        var title=card.FindViewById<TextView>(Resource.Id.card_title)!;
        title.SetTextAppearance(Resource.Style.PageSubtitle);title.SetSingleLine();
        // The name in the picker gives way to the title and the actions.
        title.LayoutParameters=new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
        var actions=card.FindViewById<LinearLayout>(Resource.Id.card_actions)!;
        actions.LayoutParameters=new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
        actions.SetGravity(GravityFlags.End|GravityFlags.CenterVertical);
        ui.LayoutInflater.Inflate(Resource.Layout.home_actions,actions,true);
        notices=actions.FindViewById<MaterialButton>(Resource.Id.home_notices)!;
        notices.Icon=ActivityIcon.Sign(ui,GlyphPaths.Attention);
        notices.IconTint=ColorStateList.ValueOf(Danger);notices.SetTextColor(Danger);
        notices.Click+=(_,_)=>OpenNotices();
        pause=actions.FindViewById<MaterialButton>(Resource.Id.home_pause)!;
        pause.Click+=(_,_)=>{if(Pair is {} current)ui.Command(current,false);};
        picker=Picker(actions,Resource.Id.home_pair_picker,GlyphPaths.Link);
        picker.Click+=(_,_)=>{
            if(shown==null)return;
            (string? Id,string Name)[] choices=[(null,T(ClientKey.AllPairs)),..shown.Select(p=>(p.Definition.Id,p.Definition.Name))];
            ChoiceMenu.Show(picker,shown.Count==1?choices[1..]:choices,Pair?.Definition.Id,Select);
        };

        var body=ui.LayoutInflater.Inflate(Resource.Layout.home_status,card.FindViewById<LinearLayout>(Resource.Id.card_body),false)!;
        card.FindViewById<LinearLayout>(Resource.Id.card_body)!.AddView(body);
        mark=body.FindViewById<ImageView>(Resource.Id.home_fin)!;
        status=body.FindViewById<TextView>(Resource.Id.home_headline)!;
        viewport=body.FindViewById<ScrollView>(Resource.Id.home_viewport)!;
        fact=body.FindViewById<TextView>(Resource.Id.home_fact)!;
        body.FindViewById<TextView>(Resource.Id.home_pair_name)!.SetCompoundDrawablesRelativeWithIntrinsicBounds(ActivityIcon.Sign(ui,GlyphPaths.Link),null,null,null);
        body.FindViewById<ImageView>(Resource.Id.home_fact_opens)!.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Next));
        body.FindViewById(Resource.Id.home_pair)!.Click+=(_,_)=>factAction?.Invoke();
        var add=body.FindViewById<MaterialButton>(Resource.Id.home_add_pair)!;
        add.Text=T(ClientKey.AddPair);add.Click+=(_,_)=>PairActivity.Open(ui);
        var pairs=body.FindViewById<LinearLayout>(Resource.Id.home_pairs)!;
        View NewLine()=>ui.LayoutInflater.Inflate(Resource.Layout.home_pair_line,pairs,false)!;
        pairLines=new(pairs,x=>x.Id,_=>NewLine(),BindLine);
        FixHeight(body,NewLine());

        nextSecond=new(ResumeSeconds);
        viewport.ScrollChange+=(_,_)=>ResumeSeconds();
        if(ui.Page.Parent is ScrollView page)page.ScrollChange+=(_,_)=>ResumeSeconds();
    }

    // One height for every state at the present text size: the headline, and below it a chosen pair with a wait of three lines or the pairs in view.
    private void FixHeight(View body,View line)
    {
        fact.Text="\n\n";
        line.Measure(0,0);
        var details=body.FindViewById(Resource.Id.home_details)!;
        details.SetMinimumHeight(line.MeasuredHeight*ui.Resources!.GetInteger(Resource.Integer.home_pairs_in_view));
        body.Measure(0,0);
        body.LayoutParameters!.Height=body.MeasuredHeight;
        details.SetMinimumHeight(0);
        fact.Text=null;
    }

    private void OpenNotices()=>ui.Run(new Notices(ui){pair=Pair}.Show);

    private void PaintStatus()
    {
        if(shown==null)return;
        var pair=Pair;
        IReadOnlyList<PairInfo> scope=pair==null?shown:[pair];
        var state=PairStateMapper.Map(scope);
        var visual=(state,ui.Appearance.Badges);
        if(paintedMark!=visual){mark.SetImageDrawable(ActivityIcon.Mark(ui,state,visual.Badges,Resource.Dimension.home_fin_size));paintedMark=visual;}
        bool empty=scope.Count==0;
        Show(mark,!empty);Show(viewport,!empty);Show(picker,!empty);
        Show(ui.Page.FindViewById(Resource.Id.home_add_pair)!,empty);
        var name=pair?.Definition.Name??T(ClientKey.AllPairs);
        Say(picker,name);NamePicker(picker,ClientKey.Pair,name);
        NamePeriod();
        var open=PairStateMapper.NoticeCount(scope);
        // A number that is not known stands in place of the sign and opens nothing.
        bool unknown=!empty && open==null;
        if(notices.Enabled==unknown) {
            notices.Enabled=!unknown;
            notices.Text=unknown?T(ClientKey.UnknownCount):null;
            notices.Icon=unknown?null:ActivityIcon.Sign(ui,GlyphPaths.Attention);
        }
        var count=unknown?string.Format(ui.GetString(Resource.String.pair_action),T(ClientKey.Notices),T(ClientKey.UnknownCount)):ClientText.OpenNotices(open);
        Show(notices,count!=null);Name(notices,count);
        Show(pause,pair!=null);
        if(pair!=null) {
            bool paused=pair.Definition.Rules.Paused;
            if(paintedPause!=paused){pause.Icon=ActivityIcon.Sign(ui,paused?GlyphPaths.Play:GlyphPaths.Pause);paintedPause=paused;}
            Name(pause,paused?T(ClientKey.ResumeSync):ui.GetString(Resource.String.home_pause));
        }
        pairLines.Update(pair==null?scope.Select(Line).OrderBy(x=>x.Rank).ThenBy(x=>x.Row.Name,StringComparer.CurrentCultureIgnoreCase).Select(x=>x.Row).ToArray():[]);
        if(pair==null)Headline(empty?T(ClientKey.EmptyPairs):Words(scope,state));
        AskNotice(pair);
        PaintPair();
        PaintEmpty();
    }

    private static void Say(TextView view,string? text){if(view.Text!=(text??string.Empty))view.Text=text;}
    private void Headline(string text){Say(status,text);Name(status,text);}

    // All Pairs says the word of a pair that is in the state of all. A fault keeps its own words, so it goes before open notices.
    private static string Words(IReadOnlyList<PairInfo> scope,TrayState state)
    {
        var words=scope.Where(p=>PairStateMapper.Map([p])==state).Select(PairStateMapper.Word).ToArray();
        return words.FirstOrDefault(word=>word!=T(ClientKey.Notices)) ?? words.FirstOrDefault() ?? PairStateMapper.StateText(state);
    }

    // Pairs that need a look come first, then those at work; a stable name order keeps the rest in place.
    private (int Rank,(string Id,string Name,TrayState State,StatusIconStyle Badges,string Word,int? Percent) Row) Line(PairInfo pair)
    {
        var state=PairStateMapper.Map([pair]);
        var rank=pair.Notices>0 || state==TrayState.NeedsAttention?0:state is TrayState.Working or TrayState.Starting or TrayState.Waiting?1:2;
        var live=Live(pair,DateTimeOffset.UtcNow);
        return (rank,(pair.Definition.Id,pair.Definition.Name,state,ui.Appearance.Badges,PairStateMapper.Word(pair),live?.ProgressName==null?(int?)null:(int)live.Percent));
    }
    private void BindLine(View row,(string Id,string Name,TrayState State,StatusIconStyle Badges,string Word,int? Percent) line)
    {
        row.FindViewById<ImageView>(Resource.Id.home_line_fin)!.SetImageDrawable(ActivityIcon.Mark(ui,line.State,line.Badges,Resource.Dimension.shell_icon_size));
        row.FindViewById<TextView>(Resource.Id.home_line_name)!.Text=line.Name;
        row.FindViewById<TextView>(Resource.Id.home_line_word)!.Text=line.Word;
        var bar=row.FindViewById<ProgressBar>(Resource.Id.home_line_progress)!;
        bar.Visibility=line.Percent==null?ViewStates.Invisible:ViewStates.Visible;
        bar.Progress=line.Percent??0;
    }

    // A Repair of the whole pair is not named by its long path, and Dropbox's page number says nothing to the user.
    private HomeActivityCard? Live(PairInfo pair,DateTimeOffset now)
    {
        if(pair.Activity is {} activity)pair=pair with {Activity=activity with {DropboxPage=null,
            RepairFolder=activity.RepairFolder==pair.Definition.LocalRoot?string.Empty:activity.RepairFolder}};
        return HomeActivityCard.Summary(pair,now,ui.GetString(Resource.String.this_phone),DeviceWords.Device);
    }
    private static bool FirstSyncRuns(PairInfo pair)=>!pair.Definition.FirstSyncDone && PairStateMapper.Map([pair]) is TrayState.Working or TrayState.Starting;

    // The chosen pair, painted again at each full second while it waits for a time and its text is on the screen. It reads nothing.
    private void PaintPair()
    {
        StopSeconds();
        if(shown==null)return;
        var pair=Pair;var now=DateTimeOffset.UtcNow;
        var block=ui.Page.FindViewById(Resource.Id.home_pair)!;
        var bar=ui.Page.FindViewById<ProgressBar>(Resource.Id.home_progress)!;
        Show(block,pair!=null);
        if(pair==null){Show(bar,false);return;}
        var live=Live(pair,now);
        var (headline,text,act)=Facts(pair,live);
        Headline(headline);
        Show(bar,live?.ProgressName!=null);
        bar.Progress=(int)(live?.Percent??0);bar.ContentDescription=live?.ProgressName;
        // A paused pair has its name in the picker only.
        var name=ui.Page.FindViewById<TextView>(Resource.Id.home_pair_name)!;
        Show(name,!pair.Definition.Rules.Paused);
        Say(name,pair.Definition.Name);Name(name,pair.Definition.Name);
        Say(fact,text);Show(fact,!string.IsNullOrEmpty(text));
        factAction=act;block.Clickable=block.Focusable=act!=null;
        Show(ui.Page.FindViewById(Resource.Id.home_fact_opens)!,act!=null);
        // Only the card of a live wait shows its seconds.
        if(live!=null && HomeActivityCard.CountsDown(pair,now) && pair.Activity?.RetryAtUtc is {} due && OnScreen())
            status.PostDelayed(nextSecond,(long)Math.Ceiling(TimeSpan.FromTicks((due-now).Ticks%TimeSpan.TicksPerSecond).TotalMilliseconds));
    }
    private bool OnScreen()
    {
        using var part=new global::Android.Graphics.Rect();
        return fact.IsShown && (!fact.IsLaidOut || fact.GetGlobalVisibleRect(part));
    }
    private void StopSeconds(){if(nextSecond!=null)status.RemoveCallbacks(nextSecond);}
    // Also after the last second, so that a wait that ended out of sight does not come back with its old seconds.
    private void ResumeSeconds(){if(Pair?.Activity?.RetryAtUtc!=null && OnScreen())PaintPair();}

    // The headline, the line below the name, and what a tap on it opens.
    private (string Headline,string? Text,Action? Act) Facts(PairInfo pair,HomeActivityCard? live)
    {
        var word=PairStateMapper.Word(pair);
        if(pair.ProblemText is {} problem)return (word,problem,OpenNotices);
        if(pair is {Running:true,Phase:nameof(PairPhase.DiskFull)})return (word,ClientText.Format(ClientKey.HomeDiskFull,DeviceWords.Device),
            ()=>Storage.FolderAccess.OpenSettings(ui,new global::Android.Content.Intent(global::Android.Provider.Settings.ActionInternalStorageSettings)));
        if(live==null || pair.Activity is not {} activity || activity.Kind==K.Idle)return PairStateMapper.Map([pair]) switch {
            TrayState.NeedsAttention=>(word,NoticeText(pair),OpenNotices),
            TrayState.Waiting when pair.HoldReason==ui.GetString(Resource.String.waiting_for_network)=>(word,T(ClientKey.HomeOffline),null),
            _=>(word,null,null) };
        if(activity.Kind==K.WaitForDropbox)return (T(ClientKey.HomeWaitForRetry),string.Join(System.Environment.NewLine,new[]{live.Headline,live.ProgressText}.Where(line=>line!=null)),null);
        if(!pair.Definition.FirstSyncDone && activity.Kind is K.CheckRemote or K.ReadLocal or K.ReadBoth or K.Compare)
            return (T(ClientKey.HomeFirstSyncChecking),activity is {Kind:K.ReadLocal or K.ReadBoth,ItemCount:{} files}?ClientText.Format(ClientKey.HomeFilesChecked,files):null,null);
        var phone=ui.GetString(Resource.String.this_phone);
        var way=live.Source is not {} source?null:live.Destination is {} target?ClientText.Format(ClientKey.HomeNow,ClientText.SideName(source,phone),ClientText.SideName(target,phone)):ClientText.SideName(source,phone);
        return (live.Headline,string.Join(ui.GetString(Resource.String.row_separator),new[]{way,live.ProgressText}.Where(part=>part!=null)),null);
    }

    private string? NoticeText(PairInfo pair)=>(Equals(asked,Tuple.Create<string?,long?>(pair.Definition.Id,pair.Notices))?onlyNotice:null) switch {
        {Code:nameof(TextKey.InfoTieRemoteWon) or nameof(TextKey.InfoNewestRemoteWon)}=>T(ClientKey.HomeNoticeDropboxKept),
        {Code:nameof(TextKey.RecycleUnavailable) or nameof(TextKey.RecycleFailed)}=>T(ClientKey.HomeNoticeBin),
        // Retry is offered only for an item that did not sync.
        {} item when NoticeOffer.Allows(item,NoticeOffer.Retry)=>T(ClientKey.HomeNoticeFailed),
        _=>ClientText.OpenNotices(pair.Notices) };

    // The reason of a chosen pair's only notice, read once in a visit when the pair or its number changes; until it is here, and when it cannot be read, the number stands alone.
    private void AskNotice(PairInfo? pair)
    {
        var question=Tuple.Create(pair?.Definition.Id,pair?.Notices);
        if(question.Equals(asked))return;
        asked=question;onlyNotice=null;
        if(pair?.Notices==1)ui.Run(async()=>{
            try {
                var read=await NoticePages.Read((query,_)=>ui.Host.Request(ScreenHost.Method(nameof(ItemList)),query),new ItemList(pair.Definition.Id,ItemList.Notices),whole:false,ui.Token);
                // After a change to another pair and back, an equal question is a newer one.
                if(!ReferenceEquals(asked,question) || read.Rows is not [var only])return;
                onlyNotice=only;
                PaintPair();
            } catch(Exception error) when(InlineFolderLoad.Expected(error)) { LogFiles.Report(nameof(ItemList),error); }
        });
    }
}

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
using PairLine = (string Id, string Name, SyncShark.Host.Presentation.TrayState State, SyncShark.Core.Contracts.StatusIconStyle Badges, string Word, string? Text, bool Chosen, bool Opens, SyncShark.Host.Presentation.HomeActivityCard? Live);
using PairPhase = SyncShark.Core.Contracts.PairPhase;
using Side = SyncShark.Core.Contracts.Side;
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
        title.SetTextAppearance(Resource.Style.RowText);title.SetSingleLine();
        var actions=card.FindViewById<LinearLayout>(Resource.Id.card_actions)!;
        ui.LayoutInflater.Inflate(Resource.Layout.home_actions,actions,true);
        notices=actions.FindViewById<MaterialButton>(Resource.Id.home_notices)!;
        notices.Icon=ActivityIcon.Sign(ui,GlyphPaths.Attention);
        notices.IconTint=ColorStateList.ValueOf(Danger);
        notices.Click+=(_,_)=>OpenNotices();
        pause=actions.FindViewById<MaterialButton>(Resource.Id.home_pause)!;
        pause.Click+=(_,_)=>{if(Pair is {} current)ui.Command(current,false);};
        picker=actions.FindViewById<MaterialButton>(Resource.Id.home_pair_picker)!;
        picker.Icon=ActivityIcon.Sign(ui,GlyphPaths.Link);
        picker.Click+=(_,_)=>{
            if(shown==null)return;
            var still=ui.StillShown();
            (string? Id,string Name)[] choices=[(null,T(ClientKey.AllPairs)),..shown.Select(p=>(p.Definition.Id,p.Definition.Name))];
            ChoiceMenu.Show(picker,shown.Count==1?choices[1..]:choices,Pair?.Definition.Id,id=>{if(still())Select(id);},GlyphPaths.Link);
        };

        var body=ui.LayoutInflater.Inflate(Resource.Layout.home_status,card.FindViewById<LinearLayout>(Resource.Id.card_body),false)!;
        card.FindViewById<LinearLayout>(Resource.Id.card_body)!.AddView(body);
        mark=body.FindViewById<ImageView>(Resource.Id.home_fin)!;
        status=body.FindViewById<TextView>(Resource.Id.home_headline)!;
        viewport=body.FindViewById<ScrollView>(Resource.Id.home_viewport)!;
        var add=body.FindViewById<MaterialButton>(Resource.Id.home_add_pair)!;
        add.Text=T(ClientKey.AddPair);add.Click+=(_,_)=>PairActivity.Open(ui);
        var pairs=body.FindViewById<LinearLayout>(Resource.Id.home_pairs)!;
        bool large=ui.Resources!.Configuration!.FontScale>=ListRow.LargeText;
        pairLines=new(pairs,x=>x.Id,_=>NewLine(pairs,large),BindLine);
        // Keep the same height budget even when trailing labels get their own lines.
        FixHeight(body,NewLine(pairs,false));

        viewport.ScrollChange+=(_,_)=>nextSecond?.Run();
        if(ui.Page.Parent is ScrollView page)page.ScrollChange+=(_,_)=>nextSecond?.Run();
    }

    // One height for every state at the present text size: the headline, and below it the pairs in view while each transfers files.
    private void FixHeight(View body,View line)
    {
        BindLine(line,("","",TrayState.Working,ui.Appearance.Badges,""," ",false,false,new("")));
        line.Measure(0,0);
        var details=body.FindViewById(Resource.Id.home_details)!;
        details.SetMinimumHeight(line.MeasuredHeight*ui.Resources!.GetInteger(Resource.Integer.home_pairs_in_view));
        body.Measure(0,0);
        body.LayoutParameters!.Height=body.MeasuredHeight;
        details.SetMinimumHeight(0);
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
        Show(ui.Page.FindViewById(Resource.Id.home_add_pair)!,empty && ui.Away==null);
        if(note!=null)ui.Note(note);
        var name=pair?.Definition.Name??T(ClientKey.AllPairs);
        NamePicker(picker,ClientKey.Pair,name);
        // The dot says that the card leaves pairs out.
        bool chosen=scope.Count!=shown.Count;
        if(picker.Activated!=chosen){picker.Activated=chosen;picker.Icon=ActivityIcon.Sign(ui,GlyphPaths.Link,chosen:chosen);}
        NamePeriod();
        var open=PairStateMapper.NoticeCount(scope);
        // While the number is not known, the sign is as grey as every button that is switched off, and opens nothing.
        bool unknown=!empty && open==null;
        if(notices.Enabled==unknown) {
            notices.Enabled=!unknown;
            notices.IconTint=unknown?pause.IconTint:ColorStateList.ValueOf(Danger);
        }
        var count=unknown?string.Format(ui.GetString(Resource.String.pair_action),T(ClientKey.Notices),T(ClientKey.UnknownCount)):ClientText.OpenNotices(open);
        Show(notices,count!=null);Name(notices,count);
        Show(pause,pair!=null && ui.Away==null);
        if(pair!=null) {
            bool paused=pair.Definition.Rules.Paused;
            if(paintedPause!=paused){pause.Icon=ActivityIcon.Sign(ui,paused?GlyphPaths.Play:GlyphPaths.Pause);paintedPause=paused;}
            Name(pause,paused?T(ClientKey.ResumeSync):ui.GetString(Resource.String.home_pause));
        }
        AskNotice(ui.Away==null?pair:null); // Only this phone tells the reason.
        var lines=PaintLines();
        if(pair==null)Headline(empty?T(ClientKey.EmptyPairs):Words(lines.Where(x=>x.State==state).Select(x=>x.Word).ToArray(),state));
        PaintEmpty();
    }

    private static void Say(TextView view,string? text){if(view.Text!=(text??string.Empty))view.Text=text;}
    private void Headline(string text){Say(status,text);Name(status,text);}

    // All Pairs says the word of a pair that is in the state of all. A fault keeps its own words, so it goes before open notices.
    private static string Words(string[] words,TrayState state)=>
        words.FirstOrDefault(word=>word!=T(ClientKey.Notices)) ?? words.FirstOrDefault() ?? PairStateMapper.StateText(state);

    // Pairs that need a look come first, then those at work; a stable name order keeps the rest in place.
    private static int Rank(PairInfo pair,TrayState state)=>
        pair.Notices>0 || state==TrayState.NeedsAttention?0:state is TrayState.Working or TrayState.Starting or TrayState.Waiting?1:2;
    // What the form of a pair shows, and no more, so that a change of something unseen binds nothing.
    private PairLine Line(PairInfo pair,bool chosen,DateTimeOffset now)
    {
        var live=Live(pair,now);
        var (headline,text,act)=Facts(pair,live,chosen);
        if(chosen)factAction=ui.Away==null?act:null; // What a tap opens is on this phone.
        return (pair.Definition.Id,pair.Definition.Name,PairStateMapper.Map([pair]),ui.Appearance.Badges,ui.Word(pair),chosen || live!=null?text:null,chosen,chosen && factAction!=null,
            live==null?null:live with {Headline=headline,Operation=null,Note=null,Contents=null,Reason=null,ProgressText=null,Percent=(int)live.Percent});
    }
    private StableRows<string,PairLine> pairLines=null!;
    private View NewLine(LinearLayout column,bool large)
    {
        var row=(LinearLayout)ui.LayoutInflater.Inflate(Resource.Layout.home_pair_line,column,false)!;
        foreach(var id in new[]{Resource.Id.home_pair_name,Resource.Id.home_line_pair_name})
            row.FindViewById<TextView>(id)!.SetCompoundDrawablesRelativeWithIntrinsicBounds(ActivityIcon.Sign(ui,GlyphPaths.Link),null,null,null);
        if(large) {
            // Give each trailing label its own line without separating the signs from the action or the arrow from the fact.
            foreach(var id in new[]{Resource.Id.home_line_pair_name,Resource.Id.home_running,Resource.Id.home_line_time}) {
                var label=row.FindViewById<TextView>(id)!;
                var beside=(LinearLayout)label.Parent!;
                beside.RemoveView(label);
                bool pair=id==Resource.Id.home_line_pair_name;
                ((LinearLayout.LayoutParams)label.LayoutParameters!).MarginStart=pair?0:Px(Resource.Dimension.home_indent);
                if(pair)label.CompoundDrawablePadding=Px(Resource.Dimension.shell_gap);
                else label.SetSingleLine(false);
                row.AddView(label,row.IndexOfChild(beside)+1);
            }
        } else {
            int width=ui.Resources!.DisplayMetrics!.WidthPixels-2*(Px(Resource.Dimension.shell_gutter)+Px(Resource.Dimension.shell_card_pad));
            row.FindViewById<TextView>(Resource.Id.home_line_pair_name)!.SetMaxWidth(width/ui.Resources.GetInteger(Resource.Integer.home_name_width_divisor));
        }
        row.FindViewById<ImageView>(Resource.Id.home_line_arrow)!.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.ForChange(RunHistory.Upload)));
        row.FindViewById<ImageView>(Resource.Id.home_fact_opens)!.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Next));
        row.Click+=(_,_)=>factAction?.Invoke();
        return row;
    }
    // The one form of a pair. The chosen one has its action in the headline of the card, so it shows its name and the time there; at rest a line of All Pairs is a name and a word.
    private void BindLine(View row,PairLine line)
    {
        var live=line.Live;
        TextView Text(int id,string? text,bool shown){var view=row.FindViewById<TextView>(id)!;Say(view,text);Show(view,shown);return view;}
        var head=row.FindViewById(Resource.Id.home_line_head)!;
        Show(head,!line.Chosen);
        head.ContentDescription=live==null?Sentence(line.Name,line.Word):Sentence(Way(live),live.Headline,line.Name);
        Sign(row,Resource.Id.home_line_fin,live?.Source?.ToString()??$"{line.State} {line.Badges}",()=>live?.Source is {} source?SideSign(source):ActivityIcon.Mark(ui,line.State,line.Badges,Resource.Dimension.shell_icon_size));
        Show(row.FindViewById(Resource.Id.home_line_way)!,live?.Destination!=null);
        Sign(row,Resource.Id.home_line_target,live?.Destination?.ToString(),()=>SideSign(live!.Destination!.Value));
        var title=Text(Resource.Id.home_line_name,live?.Headline??line.Name,true);
        if(title.MaxLines==1!=(live==null))title.SetSingleLine(live==null);
        Text(Resource.Id.home_line_word,line.Word,live==null);
        Text(Resource.Id.home_line_pair_name,line.Name,!line.Chosen && live!=null);
        var bar=row.FindViewById<ProgressBar>(Resource.Id.home_line_progress)!;
        bar.Visibility=live?.ProgressName==null?ViewStates.Invisible:ViewStates.Visible;
        bar.Progress=(int)(live?.Percent??0);
        // The time is read out with its text and not on its own.
        var name=Text(Resource.Id.home_pair_name,line.Name,line.Chosen);
        name.TooltipText=line.Name;name.ContentDescription=Sentence(line.Name,live?.Running);
        Text(Resource.Id.home_running,live?.Running,line.Chosen && live?.Running!=null);
        BindSide(row,Resource.Id.home_side_local,live?.Local);
        BindSide(row,Resource.Id.home_side_remote,live?.Remote);
        BindSide(row,Resource.Id.home_side_both,live?.Both);
        var time=line.Chosen?null:live?.Running;
        var elapsed=Text(Resource.Id.home_line_time,time,time!=null);
        var said=Sentence(line.Text,time);
        Text(Resource.Id.home_fact,line.Text,true).ContentDescription=said;
        var detail=row.FindViewById(Resource.Id.home_line_detail)!;
        bool separate=elapsed.Parent==row;
        Show(detail,separate?line.Opens || !string.IsNullOrEmpty(line.Text):said.Length!=0);
        // With no fact to speak the time, the detached label speaks for itself.
        if(separate)elapsed.ImportantForAccessibility=detail.Visibility==ViewStates.Gone?ImportantForAccessibility.Yes:ImportantForAccessibility.No;
        Show(row.FindViewById(Resource.Id.home_fact_opens)!,line.Opens);
        row.Clickable=row.Focusable=line.Opens;
    }
    // One side of a first sync or a Repair, or the comparison of both, which has no sign and no number.
    private void BindSide(View row,int id,HomeActivityCard? card)
    {
        var part=row.FindViewById(id)!;
        Show(part,card!=null);
        if(card==null)return;
        var words=card.Source==null?card.Headline:ClientText.Format(ClientKey.HomeLine,Way(card),card.Headline);
        Sign(part,Resource.Id.home_side_sign,card.Source?.ToString(),()=>SideSign(card.Source!.Value));
        Say(part.FindViewById<TextView>(Resource.Id.home_side_words)!,words);
        var found=part.FindViewById<TextView>(Resource.Id.home_side_found)!;
        Say(found,card.ProgressText);Show(found,card.ProgressText!=null);
        Sign(part,Resource.Id.home_side_complete,card.Percent>0?nameof(TrayState.Watching):null,()=>Tinted(TrayState.Watching,Resource.Color.shell_tick));
        part.ContentDescription=Sentence(words,card.ProgressText);
    }
    // A sign is drawn only when another one takes its place.
    private static void Sign(View row,int id,string? key,Func<global::Android.Graphics.Drawables.Drawable> draw)
    {
        var view=row.FindViewById<ImageView>(id)!;
        if(view.Tag?.ToString()==key)return;
        view.Tag=key==null?null:new Java.Lang.String(key);
        view.SetImageDrawable(key==null?null:draw());
    }
    private global::Android.Graphics.Drawables.Drawable SideSign(Side side)
    {
        if(side==Side.Local)return ActivityIcon.Sign(ui,GlyphPaths.Phone);
        var sign=ActivityIcon.Dropbox();sign.SetTint(ui.GetColor(Resource.Color.brand_fill));
        return sign;
    }
    private string? Way(HomeActivityCard card)
    {
        var phone=ui.GetString(Resource.String.this_phone);
        return card.Source is not {} source?null:card.Destination is not {} target?ClientText.SideName(source,phone,card.Service):
            ClientText.Format(ClientKey.HomeNow,ClientText.SideName(source,phone,card.Service),ClientText.SideName(target,phone,card.Service));
    }
    private static string Joined(string separator,params string?[] parts)=>string.Join(separator,parts.Where(part=>!string.IsNullOrEmpty(part)));
    private string Sentence(params string?[] parts)=>Joined(ui.GetString(Resource.String.row_separator),parts);

    private HomeActivityCard? Live(PairInfo pair,DateTimeOffset now)=>pair.Activity?.Kind==K.Idle?null:
        HomeActivityCard.Summary(pair,now,ui.GetString(Resource.String.this_phone),DeviceWords.Device);
    private static bool FirstSyncRuns(PairInfo pair)=>!pair.Definition.FirstSyncDone && PairStateMapper.Map([pair]) is TrayState.Working or TrayState.Starting;

    // The chosen pair or a line for each, painted again at each full second while a time on the screen counts down or up. It reads nothing.
    private PairLine[] PaintLines()
    {
        StopSeconds();
        if(shown==null)return [];
        var pair=Pair;var now=DateTimeOffset.UtcNow;
        IReadOnlyList<PairInfo> scope=pair==null?shown:[pair];
        var working=display.TakeWhile(row=>row.Line.IsWorking).ToLookup(row=>(row.Line.Pair,row.Line.Log),row=>row.Line);
        var lines=scope.Select(p=>{
            var latest=HomeActivityCard.Latest(p,working[(p.Definition.Id,p.CurrentLog)],moreWork==null,moreWork==true);
            return (Pair:p,Line:Line(latest,pair!=null,now));
        }).OrderBy(x=>Rank(x.Pair,x.Line.State)).ThenBy(x=>x.Line.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        var rows=lines.Select(x=>x.Line).ToArray();
        pairLines.Update(rows);
        if(pair!=null)Headline(rows[0].Live?.Headline??rows[0].Word);
        var column=ui.Page.FindViewById<LinearLayout>(Resource.Id.home_pairs)!;
        var times=lines.SelectMany((x,i)=>Times(x.Pair,x.Line,column.GetChildAt(i)!,now)).ToArray();
        // This paint can still move a time, so each paint is followed by a look at the settled places, which paints again only for a time on the screen. A scroll looks too, also after the last second, so that a wait that ended out of sight does not come back with its old seconds.
        nextSecond=new(()=>{if(times.Any(time=>OnScreen(time.Text)))PaintLines();});
        // To the next full second of each time; zero or less is left for a start that has passed.
        var left=times.Select(time=>(time.At-now).Ticks%TimeSpan.TicksPerSecond)
            .Select(ticks=>ticks>0?ticks:ticks+TimeSpan.TicksPerSecond).ToArray();
        if(left.Length>0)status.PostDelayed(nextSecond,(long)Math.Ceiling(TimeSpan.FromTicks(left.Min()).TotalMilliseconds));
        return rows;
    }
    // The times of a line, each with its text: the end of its wait and the start of its first sync or Repair.
    private static IEnumerable<(DateTimeOffset At,View Text)> Times(PairInfo pair,PairLine line,View row,DateTimeOffset now)
    {
        if(line.Live!=null && HomeActivityCard.CountsDown(pair,now))yield return (pair.Activity!.RetryAtUtc!.Value,row.FindViewById(Resource.Id.home_fact)!);
        if(line.Live?.Running!=null)yield return (pair.Activity!.RepairStartedAtUtc!.Value,row.FindViewById(line.Chosen?Resource.Id.home_running:Resource.Id.home_line_time)!);
    }
    private static bool OnScreen(View text)
    {
        using var part=new global::Android.Graphics.Rect();
        return text.IsShown && (!text.IsLaidOut || text.GetGlobalVisibleRect(part));
    }
    private void StopSeconds(){if(nextSecond!=null)status.RemoveCallbacks(nextSecond);}

    // The headline, the text of the form, and what a tap on it opens. A line of All Pairs has its direction in signs.
    private (string Headline,string? Text,Action? Act) Facts(PairInfo pair,HomeActivityCard? live,bool chosen)
    {
        var word=ui.Word(pair);
        if(pair.ProblemText is {} problem)return (word,problem,OpenNotices);
        if(pair.Phase==nameof(PairPhase.DiskFull))return (word,ClientText.Format(ClientKey.HomeDiskFull,ui.Words.Device),
            ()=>Storage.FolderAccess.OpenSettings(ui,new global::Android.Content.Intent(global::Android.Provider.Settings.ActionInternalStorageSettings)));
        if(live==null)return PairStateMapper.Map([pair]) switch {
            TrayState.NeedsAttention=>(word,NoticeText(pair),OpenNotices),
            TrayState.Waiting when pair.HoldReason==ui.GetString(Resource.String.waiting_for_network)=>(word,T(ClientKey.HomeOffline),null),
            _=>(word,null,null) };
        if(pair.Activity!.Kind==K.WaitForDropbox)return (T(ClientKey.HomeWaitForRetry),Joined(System.Environment.NewLine,live.Headline,live.Note,live.Reason,live.ProgressText),null);
        return (live.Headline,Sentence(chosen?Way(live):null,live.Note,live.Reason,live.ProgressText),null);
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
                PaintLines();
            } catch(Exception error) when(InlineFolderLoad.Expected(error)) { LogFiles.Report(nameof(ItemList),error); }
        });
    }
}

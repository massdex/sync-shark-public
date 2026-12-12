using System;
using System.Collections.Generic;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

internal sealed partial class HomePage
{
    private void BuildStatus()
    {
        var body=Card(ui.GetString(Resource.String.home_sync_status),Resource.Id.home_pair_picker,Resource.Drawable.ic_pairs,out picker);
        picker.SetImageDrawable(ActivityIcon.Draw(ui,null,ui.Appearance.Badges,GlyphPaths.For(FileGroup.Folders)));
        picker.Click+=(_,_)=>Choose(picker,shown.Select(p=>(p.Definition.Id,p.Definition.Name)).Prepend(((string)null,T(ClientKey.TrayAllPairs))).ToArray(),selected,Select);
        var line=new LinearLayout(ui);line.SetGravity(GravityFlags.CenterVertical);body.AddView(line);
        mark=new ImageView(ui);int size=Px(Resource.Dimension.activity_icon_size);
        status=ui.Label(string.Empty,line);
        status.LayoutParameters=new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
        line.AddView(mark,new LinearLayout.LayoutParams(size,size));
        var column=Column(body);facts=new(column,x=>x.Key,_=>ui.LayoutInflater.Inflate(Resource.Layout.home_fact,column,false),(v,x)=>{
            v.FindViewById<TextView>(Resource.Id.home_fact_label).Text=x.Key;
            var value=v.FindViewById<TextView>(Resource.Id.home_fact_value);
            if(x.Key==ui.GetString(Resource.String.editor_phone_folder)) PathLabel.Show(value,x.Value); else value.Text=x.Value;
        });
        actions=new LinearLayout(ui);body.AddView(actions);
        PairAction(Resource.Drawable.ic_sync,Resource.String.sync_now,true);pause=PairAction(Resource.Drawable.ic_pause,Resource.String.home_pause,false);
    }
    private Google.Android.Material.Button.MaterialButton PairAction(int icon,int label,bool sync)
    {
        var button=(Google.Android.Material.Button.MaterialButton)ui.LayoutInflater.Inflate(Resource.Layout.home_action,actions,false);actions.AddView(button);
        button.SetIconResource(icon);Name(button,ui.GetString(label));button.Click+=(_,_)=>{if(Pair is {} p)ui.Command(p,sync);};return button;
    }
    private void PaintStatus()
    {
        var pair=Pair;var state=PairStateMapper.Map(pair==null?shown:[pair]);
        var card=pair!=null && PairStateMapper.ShowsActivity(pair) && pair.Activity is {} a?HomeActivityCard.From(a,pair,DateTimeOffset.UtcNow,ui.GetString(Resource.String.this_phone),DeviceWords.Device):null;
        var visual=(card?.Mark??state,ui.Appearance.Badges);
        if(paintedMark!=visual){mark.SetImageDrawable(ActivityIcon.Draw(ui,visual.Item1,visual.Item2));paintedMark=visual;}
        status.Text=card?.Headline??PairStateMapper.StateText(state,pair);
        var scope=pair?.Definition.Name??T(ClientKey.TrayAllPairs);Name(picker,scope);
        Name(periodPicker,T(Periods.First(p=>p.Value==period).Label));
        actions.Visibility=pair==null?ViewStates.Gone:ViewStates.Visible;
        var rows=new List<(string,string)>{(T(ClientKey.SelectedPairLabel),scope)};
        if(pair==null){rows.AddRange(shown.GroupBy(p=>PairStateMapper.StateText(PairStateMapper.Map([p]),p)).Select(g=>(g.Key,g.Count().ToString())));
            if(shown.Count==0)rows.Add((ui.GetString(Resource.String.empty_pairs),string.Empty));}
        else { AddPairFacts(rows,pair,card);pause.SetIconResource(pair.Definition.Rules.Paused?Resource.Drawable.ic_resume:Resource.Drawable.ic_pause);
            Name(pause,ui.GetString(pair.Definition.Rules.Paused?Resource.String.resume:Resource.String.home_pause)); }
        facts.Update(rows);
    }
    private void AddPairFacts(List<(string,string)> rows,PairInfo pair,HomeActivityCard card)
    {
        foreach(var text in new[]{card?.Read,card?.Write,card?.Note,card?.Batch,card?.Bytes}.Where(t=>!string.IsNullOrEmpty(t)).Distinct())rows.Add((text,string.Empty));
        rows.Add((ui.GetString(Resource.String.editor_phone_folder),pair.Definition.LocalRoot));
        rows.Add((ui.GetString(Resource.String.editor_dropbox_folder),pair.Definition.RemoteRoot));
        rows.Add((ui.GetString(Resource.String.home_last_sync),pair.LastSuccessfulFullEnd?.ToLocalTime().ToString("g")??ui.GetString(Resource.String.health_no_sync)));
    }
}

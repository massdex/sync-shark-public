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
        picker.Click+=(_,_)=>ChoiceMenu.Show(picker,shown.Select(p=>(p.Definition.Id,p.Definition.Name)).Prepend(((string)null,T(ClientKey.TrayAllPairs))).ToArray(),selected,Select);
        var line=new LinearLayout(ui);line.SetGravity(GravityFlags.CenterVertical);body.AddView(line);
        mark=new ImageView(ui);int size=Px(Resource.Dimension.activity_icon_size);
        status=ui.Label(string.Empty,line);
        status.LayoutParameters=new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
        line.AddView(mark,new LinearLayout.LayoutParams(size,size));
        var column=Column(body);facts=new(column,x=>(x.Kind,x.Key),_=>ui.LayoutInflater.Inflate(Resource.Layout.home_fact,column,false),(v,x)=>{
            v.FindViewById<TextView>(Resource.Id.home_fact_label).Text=x.Key;
            var value=v.FindViewById<TextView>(Resource.Id.home_fact_value);
            if(x.Kind==HomeFactKind.Path) PathLabel.Show(value,x.Value); else value.Text=x.Value;
        });
        actions=new LinearLayout(ui);body.AddView(actions);
        repair=PairAction(Resource.Drawable.ic_sync,Resource.String.sync_now,true);pause=PairAction(Resource.Drawable.ic_pause,Resource.String.home_pause,false);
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
        bool empty=shown.Count==0;
        mark.Visibility=picker.Visibility=empty?ViewStates.Gone:ViewStates.Visible;
        status.Text=empty?ui.GetString(Resource.String.empty_pairs):card?.Headline??PairStateMapper.StateText(state,pair);
        var scope=pair?.Definition.Name??T(ClientKey.TrayAllPairs);NamePicker(picker,ClientKey.SelectedPairLabel,scope);
        NamePeriod();
        actions.Visibility=pair==null?ViewStates.Gone:ViewStates.Visible;
        if(empty){facts.Update([]);return;}
        var rows=new List<HomeFact>{new(HomeFactKind.Text,T(ClientKey.SelectedPairLabel),scope)};
        if(pair==null){rows.AddRange(shown.GroupBy(p=>PairStateMapper.StateText(PairStateMapper.Map([p]),p)).Select(g=>new HomeFact(HomeFactKind.Text,g.Key,g.Count().ToString())));
        }
        else { AddPairFacts(rows,pair,card);var (label,icon)=PauseAction.For(pair.Definition.Rules.Paused);
            repair.Enabled=pair.CanCancelRepair || PairStateMapper.CanStartRepair(pair);
            repair.SetIconResource(pair.CanCancelRepair ? global::Android.Resource.Drawable.IcMenuCloseClearCancel : Resource.Drawable.ic_sync);
            Name(repair,ui.GetString(pair.CanCancelRepair ? Resource.String.cancel : Resource.String.sync_now));
            pause.SetIconResource(icon);Name(pause,ui.GetString(label)); }
        facts.Update(rows);
    }
    private void AddPairFacts(List<HomeFact> rows,PairInfo pair,HomeActivityCard card)
    {
        foreach(var text in new[]{card?.Operation,card?.Note,card?.Contents,card?.Reason,card?.ProgressText}.Where(t=>!string.IsNullOrEmpty(t)).Distinct())rows.Add(new HomeFact(HomeFactKind.Text,text,string.Empty));
        rows.Add(new HomeFact(HomeFactKind.Path,ui.GetString(Resource.String.editor_phone_folder),pair.Definition.LocalRoot));
        rows.Add(new HomeFact(HomeFactKind.Text,ui.GetString(Resource.String.editor_dropbox_folder),pair.Definition.RemoteRoot));
        rows.Add(new HomeFact(HomeFactKind.Text,ui.GetString(Resource.String.home_last_sync),pair.LastSuccessfulFullEnd?.ToLocalTime().ToString("g")??ui.GetString(Resource.String.health_no_sync)));
    }

    // The kind decides how the fact is drawn; its label is display text and never a decision input.
    private enum HomeFactKind { Text, Path }
    private readonly record struct HomeFact(HomeFactKind Kind,string Key,string Value);
}

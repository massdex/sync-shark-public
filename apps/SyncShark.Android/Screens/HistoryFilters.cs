using System;
using System.Collections.Generic;
using System.Linq;
using Android.Widget;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Chip;
using Google.Android.Material.TextField;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Edits one copy of the displayed filters; dismissing the sheet never runs a query.</summary>
internal sealed class HistoryFilters(Main ui, HistoryPage history)
{
    internal void Show()
    {
        var dialog = new BottomSheetDialog(ui);
        var scroll = new ScrollView(ui); var form = new LinearLayout(ui) { Orientation=Orientation.Vertical };
        var gap = ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter); form.SetPadding(gap,gap,gap,gap);
        scroll.AddView(form); dialog.SetContentView(scroll);
        var period = history.Period; var pair = history.PairId; var ops = new HashSet<string>(history.Operations); var types = new HashSet<FileGroup>(history.Types);
        ui.Label(ClientText.Get(ClientKey.ActivityFilters),form).SetTextAppearance(Resource.Style.SectionTitle);
        var field = new TextInputLayout(ui) { Hint=ClientText.Get(ClientKey.ActivitySearch) };
        var search = new TextInputEditText(field.Context) { Text=history.Search }; search.SetSingleLine(true); field.AddView(search); form.AddView(field);
        Add(ClientKey.ActivityPeriod, new[] { (ActivityFilter.DefaultPeriod,ClientText.Get(ClientKey.Today)),("SevenDays",ClientText.Get(ClientKey.ActivityWeek)),("ThirtyDays",ClientText.Get(ClientKey.ActivityMonth)) }, v=>v==period,(v,on)=>{if(on)period=v;},true);
        Add(ClientKey.SelectedPairLabel, new[]{((string)null,ClientText.Get(ClientKey.ActivityAllPairs))}.Concat(history.Pairs.Select(p=>(p.Definition.Id,p.Definition.Name))),v=>v==pair,(v,on)=>{if(on)pair=v;},true);
        Add(ClientKey.ActivityOperation,ActivityMatch.Operations.Where(o=>o.Key!=nameof(ClientKey.FilterOnline)).Select(o=>(o.Key,ClientText.Get(o.Key))),ops.Contains,(v,on)=>{if(on)ops.Add(v);else ops.Remove(v);});
        Add(ClientKey.FilterFileType,Enum.GetValues<FileGroup>().Select(v=>(v,ClientText.Get(nameof(FileGroup)+v))),types.Contains,(v,on)=>{if(on)types.Add(v);else types.Remove(v);});
        var actions = new LinearLayout(ui); form.AddView(actions);
        var clear = new MaterialButton(ui){Text=ClientText.Get(ClientKey.ClearFilters)}; actions.AddView(clear); clear.Click+=(_,_)=>{dialog.Dismiss(); history.Clear();};
        var apply = new MaterialButton(ui){Text=ui.GetString(Resource.String.apply_filters)}; actions.AddView(apply);
        apply.Click+=(_,_)=>{history.Period=period;history.PairId=pair;history.Operations=ops;history.Types=types;history.Search=search.Text ?? string.Empty;dialog.Dismiss();history.Changed();};
        dialog.Show();

        void Add<T>(ClientKey heading,IEnumerable<(T value,string label)> choices,Func<T,bool> selected,Action<T,bool> change,bool one=false)
        {
            ui.Label(ClientText.Get(heading),form);
            var group=new ChipGroup(ui){SingleSelection=one,SelectionRequired=one}; form.AddView(group);
            foreach(var (value,label) in choices) {
                var chip=new Chip(ui){Text=label,Checkable=true}; group.AddView(chip); chip.Checked=selected(value);
                chip.CheckedChange+=(_,e)=>change(value,e.IsChecked);
            }
        }
    }
}

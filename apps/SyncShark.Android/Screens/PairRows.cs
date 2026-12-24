using System;
using System.Collections.Generic;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Binds the visible native list rows to the host's latest pair facts.</summary>
internal sealed class PairRows(Main ui) : BaseAdapter<PairInfo>
{
    internal IReadOnlyList<PairInfo> Pairs { get; private set; } = [];
    public override int Count => Pairs.Count;
    public override PairInfo this[int position] => Pairs[position];
    public override long GetItemId(int position) => position;

    internal void Update(IReadOnlyList<PairInfo> pairs)
    {
        Pairs = pairs;
        NotifyDataSetChanged();
    }

    public override View GetView(int position, View convertView, ViewGroup parent)
    {
        var view = convertView ?? ui.LayoutInflater.Inflate(Resource.Layout.pair_row, parent, false);
        if (view.Tag is not Row row) view.Tag = row = new Row(ui, view);
        row.Bind(this[position]);
        return view;
    }

    // Handlers use the facts actually displayed by this recycled row, never a captured list position.
    private sealed class Row : Java.Lang.Object
    {
        private readonly Main ui;
        private readonly View menu;
        private readonly TextView name, status, local, remote;
        private readonly ImageView fin;
        private readonly CompoundButton toggle;
        private PairInfo pair;

        internal Row(Main ui, View view)
        {
            this.ui = ui;
            menu = view.FindViewById(Resource.Id.pair_menu);
            name = view.FindViewById<TextView>(Resource.Id.pair_name_text);
            status = view.FindViewById<TextView>(Resource.Id.pair_state);
            local = view.FindViewById<TextView>(Resource.Id.pair_local_root);
            remote = view.FindViewById<TextView>(Resource.Id.pair_remote_root);
            remote.SetCompoundDrawablesRelativeWithIntrinsicBounds(ActivityIcon.Dropbox(),null,null,null);
            toggle = view.FindViewById<CompoundButton>(Resource.Id.pair_switch);
            toggle.Click += (_,_)=>{
                toggle.Checked=!pair.Definition.Rules.Paused; // Show confirmed host state, including on refusal.
                ui.Command(pair,false,chooseDuration:false);
            };
            fin = view.FindViewById<ImageView>(Resource.Id.pair_fin);
            menu.Click += (_,_)=>OpenMenu();
        }
        private void OpenMenu()
        {
            var popup=ChoiceMenu.Popup(menu); var target=pair;
            // Menu items carry icon + label; Edit opens the pair's folder settings.
            foreach(var (action,icon) in new[]{(Resource.String.pair_edit_action,Resource.Drawable.ic_settings),(Resource.String.sync_now,Resource.Drawable.ic_sync),
                PauseAction.For(target.Definition.Rules.Paused),(Resource.String.show_history,Resource.Drawable.ic_activity)})
                popup.Menu.Add(0,action,0,action).SetIcon(icon);
            var repair=popup.Menu.FindItem(Resource.String.sync_now);
            if(target.CanCancelRepair) repair.SetTitle(Resource.String.cancel).SetIcon(global::Android.Resource.Drawable.IcMenuCloseClearCancel);
            else repair.SetEnabled(PairStateMapper.CanStartRepair(target));
            popup.SetForceShowIcon(true);
            popup.MenuItemClick+=(_,e)=>{
                e.Handled=true; int action=e.Item.ItemId;
                if(action==Resource.String.pair_edit_action) PairActivity.Open(ui,target.Definition.Id);
                else if(action==Resource.String.show_history) ui.PairHistory(target.Definition.Id);
                else ui.Command(target,action==Resource.String.sync_now);
            }; popup.Show();
        }

        internal void Bind(PairInfo value)
        {
            pair = value;
            name.Text = pair.Definition.Name;
            var state = PairStateMapper.Map([pair]);
            var card = PairStateMapper.ShowsActivity(pair) && pair.Activity is {} activity
                ? HomeActivityCard.From(activity, pair, DateTimeOffset.UtcNow, ui.GetString(Resource.String.this_phone), DeviceWords.Device) : null;
            var words = card?.Headline ?? PairStateMapper.StateText(state, pair);
            status.Text = words;
            fin.SetImageDrawable(ActivityIcon.Draw(ui,state,ui.Appearance.Badges,extent:Resource.Dimension.shell_icon_size));
            toggle.Checked=!pair.Definition.Rules.Paused;
            toggle.Enabled=!PairDraft.IsUnsaved(pair.Definition);
            toggle.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),name.Text,ui.GetString(toggle.Checked?Resource.String.pause:Resource.String.resume));
            PathLabel.Show(local,pair.Definition.LocalRoot); PathLabel.Show(remote,pair.Definition.RemoteRoot);
            menu.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),name.Text,ui.GetString(Resource.String.row_options));
        }
    }
}

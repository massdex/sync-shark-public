using System;
using System.Collections.Generic;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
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
        private readonly View edit;
        private readonly TextView name, glyph, status, operation;
        private readonly Button sync, pause;
        private PairInfo pair;

        internal Row(Main ui, View view)
        {
            this.ui = ui;
            edit = view.FindViewById(Resource.Id.edit_pair);
            name = view.FindViewById<TextView>(Resource.Id.pair_name_text);
            glyph = view.FindViewById<TextView>(Resource.Id.pair_glyph);
            status = view.FindViewById<TextView>(Resource.Id.pair_state);
            operation = view.FindViewById<TextView>(Resource.Id.pair_operation);
            sync = view.FindViewById<Button>(Resource.Id.sync_pair);
            pause = view.FindViewById<Button>(Resource.Id.pause_pair);
            edit.Click += (_, _) => PairActivity.Open(ui, pair.Definition.Id);
            sync.Click += (_, _) => ui.Command(pair, true);
            pause.Click += (_, _) => ui.Command(pair, false);
        }

        private void BindMark(TrayState state)
        {
            glyph.SetText(PairStateMapper.Glyph(state) switch {
                "check" => Resource.String.glyph_check, "sync" => Resource.String.glyph_sync,
                "history" => Resource.String.glyph_history, "attention" => Resource.String.glyph_attention,
                "pause" => Resource.String.glyph_pause, _ => Resource.String.glyph_info
            });
            glyph.SetTextColor(ui.GetColorStateList(state switch {
                TrayState.Watching => Resource.Color.mark_watching, TrayState.Working => Resource.Color.mark_working,
                TrayState.Waiting => Resource.Color.mark_waiting,
                TrayState.NeedsAttention or TrayState.Refused or TrayState.Unreachable => Resource.Color.mark_attention,
                _ => Resource.Color.mark_neutral
            }));
        }

        internal void Bind(PairInfo value)
        {
            pair = value;
            name.Text = pair.Definition.Name;
            var state = PairStateMapper.Map([pair]);
            var words = PairStateMapper.StateText(state, pair);
            status.Text = words;
            BindMark(state);
            var headline = pair.Activity is {} activity
                ? HomeActivityCard.From(activity, pair, DateTimeOffset.UtcNow, ui.GetString(Resource.String.this_phone), ui.GetString(Resource.String.device_phone)).Headline : null;
            operation.Text = headline;
            operation.Visibility = headline == null ? ViewStates.Gone : ViewStates.Visible;
            pause.SetText(pair.Definition.Rules.Paused ? Resource.String.resume : Resource.String.pause);
            var format = ui.GetString(Resource.String.pair_action);
            var label = string.Format(format, name.Text, words);
            edit.ContentDescription = headline == null ? label : string.Join(Environment.NewLine, label, headline);
            sync.ContentDescription = string.Format(format, name.Text, sync.Text);
            pause.ContentDescription = string.Format(format, name.Text, pause.Text);
        }
    }
}

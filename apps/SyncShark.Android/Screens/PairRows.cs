using System.Collections.Generic;
using System.Text.Json;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;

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
        private readonly TextView name, status, operation;
        private readonly Button sync, pause;
        private PairInfo pair;

        internal Row(Main ui, View view)
        {
            this.ui = ui;
            edit = view.FindViewById(Resource.Id.edit_pair);
            name = view.FindViewById<TextView>(Resource.Id.pair_name_text);
            status = view.FindViewById<TextView>(Resource.Id.pair_state);
            operation = view.FindViewById<TextView>(Resource.Id.pair_operation);
            sync = view.FindViewById<Button>(Resource.Id.sync_pair);
            pause = view.FindViewById<Button>(Resource.Id.pause_pair);
            edit.Click += (_, _) => PairActivity.Open(ui, pair.Definition.Id);
            sync.Click += (_, _) => ui.Command(pair, true);
            pause.Click += (_, _) => ui.Command(pair, false);
        }

        internal void Bind(PairInfo value)
        {
            pair = value;
            name.Text = pair.Definition.Name;
            // Use the existing words, without classifying unknown phases as healthy.
            var words = pair.ProblemText ?? pair.Phase ?? ui.GetString(Resource.String.stopped);
            status.Text = string.Format(ui.GetString(Resource.String.status_line), words);
            var activity = pair.Activity;
            var kind = activity == null ? null : JsonNamingPolicy.KebabCaseLower.ConvertName(activity.Kind.ToString()).Replace('-', ' ');
            var detail = activity?.WaitReason ?? activity?.WritePath ?? activity?.ReadPath ?? activity?.RepairFolder;
            operation.Text = detail == null ? kind : string.Format(ui.GetString(Resource.String.operation_path), kind, detail);
            operation.Visibility = activity == null ? ViewStates.Gone : ViewStates.Visible;
            pause.SetText(pair.Definition.Rules.Paused ? Resource.String.resume : Resource.String.pause);
            var format = ui.GetString(Resource.String.pair_action);
            edit.ContentDescription = string.Format(format, name.Text, words);
            sync.ContentDescription = string.Format(format, name.Text, sync.Text);
            pause.ContentDescription = string.Format(format, name.Text, pause.Text);
        }
    }
}

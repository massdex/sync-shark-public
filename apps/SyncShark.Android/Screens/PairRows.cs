using System;
using System.Collections.Generic;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using PairDef = SyncShark.Core.Contracts.PairDef;

namespace SyncShark.Android.Screens;

/// <summary>Binds the visible native list rows to the host's latest pair facts.</summary>
internal sealed class PairRows(Main ui) : BaseAdapter<PairInfo>
{
    private IReadOnlyDictionary<string,string>? accounts;
    internal IReadOnlyList<PairInfo> Pairs { get; private set; } = [];
    public override int Count => Pairs.Count;
    public override PairInfo this[int position] => Pairs[position];
    public override long GetItemId(int position) => position;

    /// <summary>Shows these pairs; an account with a name in <paramref name="names"/> stands behind its Dropbox path.</summary>
    internal void Update(IReadOnlyList<PairInfo> pairs, IReadOnlyDictionary<string,string>? names = null)
    {
        Pairs = pairs; accounts = names;
        NotifyDataSetChanged();
    }

    public override View GetView(int position, View? convertView, ViewGroup? parent)
    {
        var view = convertView ?? ui.LayoutInflater.Inflate(Resource.Layout.pair_row, parent, false)!;
        if (view.Tag is not Row row) view.Tag = row = new Row(ui, view, this[position]);
        row.Bind(this[position],accounts?.GetValueOrDefault(this[position].Definition.ConnectionId));
        return view;
    }

    /// <summary>A folder by its names below the root that every pair of its side has; the root itself by the name it has for the user.</summary>
    internal static string Place(string path, string root, string name)
    {
        var inside = path == root ? string.Empty : path.StartsWith(root + "/", StringComparison.Ordinal) ? path[root.Length..] : path;
        var folders = inside.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return folders.Length == 0 ? name : string.Join(" / ", folders);
    }

    // Handlers use the facts actually displayed by this recycled row, never a captured list position.
    private sealed class Row : Java.Lang.Object
    {
        private readonly Main ui;
        private readonly View menu;
        private readonly TextView name, status, local, remote;
        private readonly ImageView fin;
        private readonly CompoundButton toggle;
        private readonly string shared = FolderAccess.SharedRoot;
        private PairInfo pair;

        internal Row(Main ui, View view, PairInfo first)
        {
            this.ui = ui; pair = first;
            menu = view.FindViewById(Resource.Id.pair_menu)!;
            name = view.FindViewById<TextView>(Resource.Id.pair_name_text)!;
            status = view.FindViewById<TextView>(Resource.Id.pair_state)!;
            local = view.FindViewById<TextView>(Resource.Id.pair_local_root)!;
            remote = view.FindViewById<TextView>(Resource.Id.pair_remote_root)!;
            local.SetCompoundDrawablesRelativeWithIntrinsicBounds(ActivityIcon.Sign(ui,GlyphPaths.Phone),null,null,null);
            remote.SetCompoundDrawablesRelativeWithIntrinsicBounds(ActivityIcon.Dropbox(),null,null,null);
            toggle = view.FindViewById<CompoundButton>(Resource.Id.pair_switch)!;
            toggle.Click += (_,_)=>{
                toggle.Checked=!pair.Definition.Rules.Paused; // Show confirmed host state, including on refusal.
                ui.Command(pair,false,chooseDuration:false);
            };
            fin = view.FindViewById<ImageView>(Resource.Id.pair_fin)!;
            menu.Click += (_,_)=>OpenMenu();
        }
        private void OpenMenu()
        {
            var target=pair; var id=target.Definition.Id; bool paused=target.Definition.Rules.Paused;
            var popup=ChoiceMenu.Sheet(ui,target.Definition.Name); var still=ui.StillShown();
            void Add(string label,string? sign,Action act,bool enabled=true)=>ChoiceMenu.Add(popup,label,sign,act,enabled:enabled);
            void History()=>Add(ui.GetString(Resource.String.show_history),GlyphPaths.Activity,()=>{ if(still()) ui.PairHistory(id); });
            if(ui.Away!=null) { // Everything else acts on this phone, where a pair can have the same ID.
                History();
                popup.Show();
                return;
            }
            Add(ui.GetString(Resource.String.pair_edit_action),GlyphPaths.Edit,()=>PairActivity.Open(ui,id));
            if(target.CanCancelRepair) Add(ClientText.Get(ClientKey.CancelRepair),GlyphPaths.Close,()=>ui.Command(target,true));
            else Add(ClientText.Get(ClientKey.RepairNow),GlyphPaths.For(TrayState.Working),()=>ui.Command(target,true),!paused && PairStateMapper.CanStartRepair(target));
            if(paused) Add(ClientText.Get(ClientKey.ResumeSync),GlyphPaths.Play,()=>ui.Command(target,false));
            else {
                Add(ClientText.Get(ClientKey.PauseSync),GlyphPaths.Pause,()=>ui.Command(target,false,chooseDuration:false));
                Add(ui.GetString(Resource.String.home_pause),GlyphPaths.Clock,()=>ui.Command(target,false));
            }
            History();
            var link=DropboxFolderLink.Build(target.Definition.RemoteRoot);
            ChoiceMenu.AddCopy(popup,ui,ClientText.Format(ClientKey.CopyLocalPath,DeviceWords.Device),target.Definition.LocalRoot);
            ChoiceMenu.AddLink(popup,ui,ClientKey.OpenRemoteFolder,link);
            ChoiceMenu.AddCopy(popup,ui,ClientText.Get(ClientKey.CopyRemoteLink),link);
            Add(ClientText.Get(ClientKey.ConfirmKeepRoots),GlyphPaths.For(TrayState.Watching),()=>Accept(target.Definition,keep:true));
            Add(ClientText.Get(ClientKey.ConfirmResetRoots),null,()=>Accept(target.Definition,keep:false));
            Add(ClientText.Get(ClientKey.DuplicatePairFields),GlyphPaths.Copy,()=>PairActivity.Open(ui,template:id));
            Add(ClientText.Get(ClientKey.RemovePairMenu),GlyphPaths.RemovePair,()=>ui.Run(()=>Pair.RemoveQuestion(ui,target.Definition)));
            popup.Show();
        }
        private void Accept(PairDef definition,bool keep) => ui.Run(async()=>
            await Pair.AcceptExisting(ui,definition,await Pair.Accounts(ui),keep,FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide));

        internal void Bind(PairInfo value,string? account)
        {
            pair = value;
            name.Text = pair.Definition.Name;
            status.Text = ui.Word(pair);
            fin.SetImageDrawable(ActivityIcon.Mark(ui,PairStateMapper.Map([pair]),ui.Appearance.Badges,Resource.Dimension.shell_icon_size));
            toggle.Visibility=ui.Away==null?ViewStates.Visible:ViewStates.Gone;
            toggle.Checked=!pair.Definition.Rules.Paused;
            toggle.Enabled=!PairDraft.IsUnsaved(pair.Definition);
            toggle.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),name.Text,ClientText.Get(toggle.Checked?ClientKey.PauseSync:ClientKey.ResumeSync));
            Folder(local,ui.Away?.Device?.Name ?? ui.GetString(Resource.String.this_phone),Place(pair.Definition.LocalRoot,shared,ui.GetString(Resource.String.picker_storage)));
            // A long line is cut in its middle and keeps its end: the account, and in front of a short account name also the last folder.
            var place=Place(pair.Definition.RemoteRoot,string.Empty,ClientText.Get(ClientKey.Dropbox));
            Folder(remote,ClientText.Get(ClientKey.Dropbox),account==null?place:place+ui.GetString(Resource.String.row_separator)+account);
            menu.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),name.Text,ui.GetString(Resource.String.row_options));
        }
        private void Folder(TextView view,string side,string place)
        {
            PathLabel.Show(view,place);
            view.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),side,place);
        }
    }
}

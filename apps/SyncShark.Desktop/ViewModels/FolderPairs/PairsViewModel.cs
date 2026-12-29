using PathNames = SyncShark.Core.Contracts.PathNames;
using OptionKeys = SyncShark.Cli.Shared.OptionKeys;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Owns the released pair list, inline rules draft, and pair-scoped actions.</summary>
public sealed partial class PairsViewModel : ViewModelBase
{
    /// <summary>The account directory shared by the pair cards and the add-pair dialog.</summary>
    public Connections.ConnectionsViewModel Accounts { get; }
    /// <summary>The window's choice of device; the pairs of another one are only looked at.</summary>
    internal Runs.DeviceChoice? Devices { get; init; }
    /// <summary>Whether the pairs are another device's.</summary>
    public bool Away => Devices?.Away==true;
    /// <summary>What the page says without a pair.</summary>
    public string EmptyText => Devices?.EmptyText(ClientKey.EmptyPairs) ?? ClientText.Get(ClientKey.EmptyPairs);
    /// <summary>The open pair's folder trees.</summary>
    public PairFolders Folders { get; }
    private readonly PairRename renames;
    private readonly IStructuredHost host;
    private readonly IDialogService dialogs;
    private string search = "", draft = "", baseline = "";
    private PairInfo? selected;

    /// <summary>Connects the pair list and inline editor to host commands, dialogs, and location actions.</summary>
    /// <param name="configured">Every configured pair, when <paramref name="host"/> lists only some (an account scope); defaults to the host's pairs.</param>
    public PairsViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external, Connections.ConnectionsViewModel accounts, Func<IReadOnlyCollection<PairInfo>>? configured = null)
    {
        this.host = host; this.dialogs = dialogs; Accounts = accounts; Folders = new(this,host,folderDraft); renames = new(this,host,dialogs); this.configured = configured ?? (() => host.Pairs);
        accounts.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(accounts.Options) or nameof(accounts.Names)) OnPropertyChanged(nameof(AccountOptions)); };
        NewFilesOnlineOnly = new(host, dialogs, rules => rules.NewFilesOnlineOnly, (id, value) => new PairUpdate(id, NewFilesOnlineOnly: value));
        ExplorerIcon = new(host, dialogs, rules => rules.DropboxIcon, (id, value) => new PairUpdate(id, DropboxIcon: value),
            new Dictionary<bool,string> { [false]=ClientText.Get(ClientKey.AppName), [true]=ClientText.Get(ClientKey.Dropbox) });
        FixNames = new(host, dialogs, rules => rules.FixWindowsNames switch { true=>PairUpdate.On, false=>PairUpdate.Off, null=>PairUpdate.AsApp }, (id, value) => new PairUpdate(id, FixWindowsNames: value),
            new Dictionary<string,string> { [PairUpdate.AsApp]=ClientText.Get(ClientKey.FixNamesAsApp), [PairUpdate.On]=ClientText.Get(ClientKey.FixNamesOn), [PairUpdate.Off]=ClientText.Get(ClientKey.FixNamesOff) });
        // Renaming edits the card's header only; it neither opens that card's editor nor touches another card's draft.
        BeginRename = Bind(target => { if (target is PairInfo p && Pairs.FirstOrDefault(r => r.Facts.Definition.Id == p.Definition.Id) is {} row) renames.Open(row); return Task.CompletedTask; }, target => target is PairInfo);
        CancelRename = Command(() => { if (renames.Row is {} row) renames.Drop(row); });
        Rename = Command(async () => { if (renames.Row is {} row) await renames.Commit(row); });
        Add = Bind(AddPairAsync, source => source is null or PairDef);
        ConnectAccount = Restarting(() => Accounts.ConnectAccount(reply => ErrorMessage = reply.IsOk() ? Accounts.ReadFailure : HostOutcomeText.Display(reply)));
        Remove = Bind(target => RemovePairAsync(target,host.BindCommand()), _=>true);
        PickFile = Command(() => PickItem(dialogs.PickFile));
        BrowseLocal = Command(() => PickItem(path => dialogs.PickFolder(path), browse:true));
        PickFolder = Command(() => PickItem(path => dialogs.PickFolder(path)));
        KeepOnPc = Command(() => PinItem(true),HasItem); FreeSpace = Command(() => PinItem(false),HasItem);
        KeepRoots = Bind(async target=>{ if((target as PairInfo??Selected) is {} p) await AcceptRoots(p,OptionKeys.KeepValue,host.BindCommand()); },_=>true); ResetRoots=Bind(async target=>{ if((target as PairInfo??Selected) is {} p) await AcceptRoots(p,OptionKeys.FirstSyncValue,host.BindCommand()); },_=>true);
        AddPreset = Command<string>(preset => {
            Draft = PairDraft.IgnoreText(PairDraft.Ignores(Draft, preset));
            ClearError();
        });
        AddRule = Command(()=>{ Draft=PairDraft.IgnoreText(PairDraft.Ignores(Draft,RuleInput)); RuleInput=""; ClearError(); });
        Save=Command(()=>SaveOnce()); Discard=Command(()=>{ if(saving!=null) return; ClearError(); if(Selected is {} p && PairDraft.IsUnsaved(p.Definition)) { Open(null); return; } ClearFolderDraft(); Draft=baseline; RuleInput=""; if(SelectedRow is {} row) row.PendingName=null; renames.Open(null); if(moving!=null || Folders.ProjectUnchanged || Folders.SelectionError) { moving=null; Folders.LoadTrees(selected?.Definition); OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(EditsAllowed)); } });
        TogglePause=Bind(target=>(target as PairInfo??Selected) is {} p ? PausePair(p,!p.Definition.Rules.Paused) : Task.CompletedTask,_=>true);
        Sync=PairActions.PairAction(host,target=>target as PairInfo ?? SelectedRow?.Facts,text=>ErrorMessage=text,()=>ResolveDraft(),canStart:()=>!Sync!.IsExecuting,failuresOnly:true);
        Pause=Bind(value=>value is ValueTuple<PairInfo,string?> item ? PausePair(item.Item1,true,item.Item2) : PausePair(Selected,true),_=>true);
        Resume=Bind(value=>PausePair(value as PairInfo??Selected,false),_=>true);
        OpenLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenLocalFolder(p.Definition.LocalRoot); });
        CopyLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(p.Definition.LocalRoot); });
        OpenRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenLink(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        CopyRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        SyncAll = Command(async () => { if (await ResolveDraft()) ErrorMessage = await SyncAllCoordinator.RepairSyncingPairs(host,host.Pairs,failuresOnly:true); });
        ClearFilters = Command(() => Search = ""); Refresh(); SelectedRow = Pairs.FirstOrDefault();
    }
    // Opens a new draft, from a template pair when one is given, once any open draft is resolved.
    private async Task AddPairAsync(object? source) {
        if (!await SelectAsync(null)) return;
        ClearError();
        if (host.UnavailableReason is {} reason) ErrorMessage = reason; else { await Accounts.LoadAccounts(); if (Accounts.ReadFailure is {} failure) ErrorMessage = failure; }
        await SelectAsync(PairDraft.New(source as PairDef,Accounts.Names,configured().Select(p=>p.Definition.Name)));
    }
    // Removes the target (or selected) pair after confirmation; a host that offers to keep or drop its cloud copies asks once more.
    private async Task RemovePairAsync(object? target,IStructuredHost bound) {
        if ((target as PairInfo ?? Selected) is not {} p || !await ResolveDraft() || !dialogs.Confirm(ConfirmRequest.ForPair(p.Definition,ClientKey.RemoveConfig,ClientKey.RemoveConfigTitle))) return;
        var result=await bound.Call(HostMethods.PairRemove,new RemovePair(p.Definition.Id));
        if(result.Status==ApiResult.Choice && ApiExchange.Optional<Removal>(result) is {Choices:{} choices}) {
            if (!choices.Contains(OptionKeys.DownloadValue) || !choices.Contains(OptionKeys.NowValue)) { ErrorMessage=HostOutcomeText.Failure(p.Definition.Name,result); return; }
            var answer=dialogs.Choose(new(ClientText.Get(ClientKey.Remove),p.Definition.Name+Environment.NewLine+ClientText.Get(ClientKey.RemoveCloudCopies),ClientText.Get(ClientKey.RemoveDownload),ClientText.Get(ClientKey.Cancel),false,ClientText.Get(ClientKey.RemoveNow), IsAlternateDestructive: true));
            if(answer==null) return;
            result=await bound.Call(HostMethods.PairRemove,new RemovePair(p.Definition.Id,answer.Value?OptionKeys.DownloadValue:OptionKeys.NowValue));
        }
        if (HostOutcomeText.TryAgain(result,dialogs) && bound.Pairs.FirstOrDefault(row => row.Definition.Id == p.Definition.Id) is {} current) {
            await RemovePairAsync(current,bound); return;
        }
        if(result.IsOk() && Selected?.Definition.Id==p.Definition.Id) await SelectAsync(null);
        if(result.IsOk()) Refresh(false); ErrorMessage=HostOutcomeText.Failure(p.Definition.Name,result);
    }
    /// <summary>Filters the displayed pairs by name without changing configuration.</summary>
    public string Search
    {
        get => search;
        set => _ = Filter(value);
    }
    private async Task Filter(string value) {
        var next=host.Pairs.FirstOrDefault(p=>Matches(p,value));
        if (!Away && (selected==null || !Matches(selected,value))) {
            if(!await SelectAsync(next)) { OnPropertyChanged(nameof(Search)); return; }
        }
        if(SetProperty(ref search,value,nameof(Search))) { OnPropertyChanged(nameof(FilterActive)); Refresh(); }
    }
    internal async Task<bool> SelectAsync(PairInfo? next) {
        if(next?.Definition.Id==selected?.Definition.Id) return true;
        if(Away || !await ResolveDraft()) { OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); return false; }
        Open(next==null ? null : host.Pairs.FirstOrDefault(p=>p.Definition.Id==next.Definition.Id) ?? (PairDraft.IsUnsaved(next.Definition) ? next : null));
        return next?.Definition.Id==selected?.Definition.Id;
    }
    /// <summary>Empties the page for another device's pairs, which can have the same IDs.</summary>
    // Only leaving this device clears its error; one that comes while others are shown is told after the return.
    internal void Clear(bool leaves) { if(leaves) ClearError(); cards.Clear(); Pairs.Clear(); OnPropertyChanged(nameof(Away)); Open(null); }
    private void Open(PairInfo? next) {
        ClearFolderDraft(); moving=null; RuleInput=""; PathText="";
        selected=next;
        if (SelectedRow is {} row && selected is {} latest && SamePair(row.Facts,latest)) selected=row.Facts;
        LoadDraft(selected); Folders.LoadTrees(selected?.Definition); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); renames.Open(null);
        if(selected!=null&&!Matches(selected,Search)) Search="";
        else Refresh();
        NotifySelection();
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PairRow> Pairs { get; } = [];
    // Every configured pair's card, listed or filtered out (by name or account), by pair ID.
    private readonly Dictionary<string,PairRow> cards = [];
    private readonly Func<IReadOnlyCollection<PairInfo>> configured;
    /// <summary>The stable list item for the open editor.</summary>
    public PairRow? SelectedRow { get => Pairs.FirstOrDefault(r=>r.Facts.Definition.Id==selected?.Definition.Id); set { if(value!=null) Selected=value.Facts; } }
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected { get => selected; set { if (value!=null && selected != value) _=SelectAsync(value); } }
    /// <summary>Opens a configured pair by host identity, including one outside the current filter.</summary>
    public void SelectPair(string? id) => Selected = host.Pairs.FirstOrDefault(pair => pair.Definition.Id == id);
    /// <summary>One excluded folder or ignore rule, with the command that syncs the folder again or removes the rule.</summary>
    public sealed record RuleRow(string Title,string Subtitle,AsyncRelayCommand PrimaryCommand,bool Folder=false) {
        public string PrimaryLabel => ClientText.Get(Folder?ClientKey.SyncAgain:ClientKey.Remove);
        public string PrimaryIcon => Folder?"sync":"delete";
    }
    public IEnumerable<RuleRow> IgnoreRows => IgnoreRule.ParseForEdit(Draft).Select(rule=>new RuleRow(rule.Value,ClientText.Get(rule.Kind.ToString()),Command(()=>Draft=PairDraft.IgnoreText(IgnoreRule.ParseForEdit(Draft).Where(r=>r!=rule)))))
        .Append(new(IgnoreRule.Reserved.Value,global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason),Command(()=>{},()=>false)));
    public string RuleInput {get=>ruleInput;set{ if(SetProperty(ref ruleInput,value)) EditsChanged(); }}
    private string ruleInput="";
    public AsyncRelayCommand AddRule {get;}
    /// <summary>Editable ignore rules that have not necessarily been saved.</summary>
    public string Draft { get => draft; set { if(SetProperty(ref draft,value)) { OnPropertyChanged(nameof(IgnoreRows)); EditsChanged(); } } }
    /// <summary>The name typed for the card whose name box is open, else the open card; editing it does not change the pair until Rename.</summary>
    public string NameDraft { get => renames.Draft; set => renames.Draft = value; }
    /// <summary>Updates the typed card's name independently of the ignore rules draft.</summary>
    public AsyncRelayCommand Rename {get;}
    /// <summary>Notifies that the typed or shown name of a card changed.</summary>
    internal void NameChanged() { OnPropertyChanged(nameof(NameDraft)); EditsChanged(); }
    /// <summary>Shows the open pair as the host has just saved it, before the next status read.</summary>
    internal void ShowSaved(PairDef saved) { if (Selected is {} current && current.Definition.Id == saved.Id) { selected = current with { Definition = saved }; OnPropertyChanged(nameof(Selected)); } }
    /// <summary>Turns the given card's name into a text box, without opening the card.</summary>
    public AsyncRelayCommand BeginRename {get;}
    /// <summary>Closes the header name box without renaming.</summary>
    public AsyncRelayCommand CancelRename {get;}
    /// <summary>The open pair's Explorer icon choice.</summary>
    public Settings.PairPreference<bool> ExplorerIcon { get; }
    /// <summary>The open pair's automatic rename choice: as in Settings, on or off.</summary>
    public Settings.PairPreference<string> FixNames { get; }
    /// <summary>The open pair's choice to keep new Dropbox files online only; existing local copies stay.</summary>
    public Settings.PairPreference<bool> NewFilesOnlineOnly { get; }
    /// <summary>The relative path used for the next exclusion or inclusion.</summary>
    public string PathText { get => pathText; set { if(SetProperty(ref pathText,value)){KeepOnPc.RaiseCanExecuteChanged();FreeSpace.RaiseCanExecuteChanged();} } }
    private bool HasItem()=>!string.IsNullOrWhiteSpace(PathText);
    private string pathText = "";
    /// <summary>Selects an existing file within this pair.</summary>
    public AsyncRelayCommand PickFile { get; }
    /// <summary>Selects a folder within this pair.</summary>
    public AsyncRelayCommand PickFolder { get; }
    public AsyncRelayCommand BrowseLocal { get; }
    /// <summary>Requests local availability of the chosen path.</summary>
    public AsyncRelayCommand KeepOnPc { get; }
    /// <summary>Requests online-only availability of the chosen path.</summary>
    public AsyncRelayCommand FreeSpace { get; }
    /// <summary>Opens a new unsaved pair in the pair editor; Save creates it.</summary>
    public AsyncRelayCommand Add {get;}
    /// <summary>Confirms removal of the selected pair's configuration, not its files.</summary>
    public AsyncRelayCommand Remove {get;}
    /// <summary>Confirms acceptance of the folders while retaining history.</summary>
    public AsyncRelayCommand KeepRoots {get;}
    /// <summary>Confirms acceptance of the folders with a fresh first sync.</summary>
    public AsyncRelayCommand ResetRoots {get;}
    /// <summary>Adds common rules to the draft without saving the pair.</summary>
    public AsyncRelayCommand AddPreset { get; }
    /// <summary>Saves everything edited in the open pair: a new or moved pair as one, otherwise its folders, name and ignore rules.</summary>
    public AsyncRelayCommand Save {get;}
    /// <summary>Drops everything edited in the open pair since its last save, or the whole pair when it is new.</summary>
    public AsyncRelayCommand Discard {get;}
    /// <summary>Requests a terminal Repair for the selected pair.</summary>
    public AsyncRelayCommand Sync {get;}
    /// <summary>Changes the persistent live-sync setting for the selected pair.</summary>
    public AsyncRelayCommand TogglePause {get;}
    /// <summary>Requests a pause for the selected pair.</summary>
    public AsyncRelayCommand Pause {get;}
    /// <summary>Requests resumption for the selected pair.</summary>
    public AsyncRelayCommand Resume {get;}
    /// <summary>Opens the selected pair's PC folder using the external-actions service.</summary>
    public AsyncRelayCommand OpenLocal {get;}
    /// <summary>Copies the selected pair's PC path to the clipboard.</summary>
    public AsyncRelayCommand CopyLocal {get;}
    /// <summary>Passes the selected Dropbox location to the offline external-actions service.</summary>
    public AsyncRelayCommand OpenRemote {get;}
    /// <summary>Copies a Dropbox web link for the selected folder.</summary>
    public AsyncRelayCommand CopyRemote {get;}
    /// <summary>Runs Repair for pairs that are not paused after resolving pending edits.</summary>
    public AsyncRelayCommand SyncAll { get; }
    public bool FilterActive => Search.Length!=0;
    /// <summary>Clears the name filter without changing pair configuration.</summary>
    public AsyncRelayCommand ClearFilters {get;}
    private void PickItem(Func<string?,string?> pick, bool browse=false) {
        if (Selected is not {} p || pick(p.Definition.LocalRoot) is not {} path || Selected?.Definition.Id!=p.Definition.Id) return;
        if (browse) { Folders.PickRoot(OptionKeys.LocalValue,path); return; }
        PathText = "";
        var relative=FolderSelection.Relative(OptionKeys.LocalValue,p.Definition.LocalRoot,path);
        if (relative is null) throw new InvalidOperationException(ClientText.Get(ClientKey.ExplorerOutsidePair));
        PathText=relative.Length==0 ? "" : PathNames.NormalizeCommandPath(relative);
        ClearError();
    }
    private async Task PinItem(bool pinned) {
        if (Selected is not {} p) return;
        var path = PathNames.NormalizeCommandPath(PathText);
        await PinPath(p.Definition,path,pinned);
    }
    internal async Task PinPath(PairDef pair,string path,bool pinned) {
        var reply = await host.Call(HostMethods.ItemPin, new Pin(pair.Id, path, pinned));
        ErrorMessage = HostOutcomeText.Failure(pair.Name,reply);
    }
    public bool CanPause => Selected?.Definition.Rules.Paused==false;
    private async Task PausePair(PairInfo? target,bool paused,string? duration=null) { if(target is {} p) ErrorMessage=await PairActions.Pause(host,p,paused,dialogs,duration,failuresOnly:true); }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh(bool keepSelection = true) {
        var pairs = host.Pairs;
        var rows = pairs.ToList();
        var next = rows.Find(p => p.Definition.Id == selected?.Definition.Id);
        if (keepSelection && next == null && selected != null) rows.Add(next = selected);

        bool changed = !PairDef.SameValues(selected?.Definition,next?.Definition);
        if (changed) {
            if (Draft == baseline && Editable) LoadDraft(next);
            if (selected?.Definition.Id != next?.Definition.Id) { moving=null; RuleInput=""; PathText=""; Folders.LoadTrees(next?.Definition); }
            // The trees list one pair's folders; when its account or folders change (a move, the CLI), they are listed again.
            else if (next is {} n && selected is {} s && PairDraft.RootsChanged(s.Definition, n.Definition)) { moving=null; ClearFolderDraft(); Folders.LoadTrees(n.Definition); }
            selected=next; Folders.ShowStates();
            foreach(var root in Folders.LocalTree.Concat(Folders.RemoteTree)) root.NotifyState();
        }
        // A card lives as long as its pair; the filter only chooses which cards are listed, so a hidden card keeps its typed name.
        foreach(var gone in cards.Keys.Except(configured().Select(p=>p.Definition.Id).Concat(rows.Select(p=>p.Definition.Id))).ToArray()) cards.Remove(gone);
        var visible=rows.Where(p=>p.Definition.Id==selected?.Definition.Id || Matches(p,Search)).ToArray();
        for(int i=0;i<visible.Length;i++) {
            var facts=visible[i];
            if(!cards.TryGetValue(facts.Definition.Id,out var row)) cards[facts.Definition.Id]=row=new(facts);
            if(!SamePair(row.Facts,facts)) row.Facts=facts;
            var at=Pairs.IndexOf(row);
            if(at<0) Pairs.Insert(i,row); else if(at!=i) Pairs.Move(at,i);
        }
        while(Pairs.Count>visible.Length) Pairs.RemoveAt(Pairs.Count-1);
        renames.CloseUnlisted(); OnPropertyChanged(nameof(EmptyText));
        if (changed) NotifySelection();
        Sync.RaiseCanExecuteChanged();
    }
    private void NotifySelection() { ExplorerIcon.Select(selected); FixNames.Select(selected); NewFilesOnlineOnly.Select(selected); _=LoadExclusions(); OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(CanPause)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed)); }
    private static bool Matches(PairInfo pair,string text) => pair.Definition.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase);
    private static bool SamePair(PairInfo a,PairInfo b) => a==b ||
        PairDef.SameValues(a.Definition,b.Definition) && a with {Definition=b.Definition}==b;
}

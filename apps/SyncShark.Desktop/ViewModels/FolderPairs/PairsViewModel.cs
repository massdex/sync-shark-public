using PathNames = SyncShark.Core.Contracts.PathNames;
using OptionKeys = SyncShark.Cli.Shared.OptionKeys;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Owns the released pair list, inline rules draft, and pair-scoped actions.</summary>
public sealed partial class PairsViewModel : ViewModelBase
{
    /// <summary>The account directory shared by the pair cards and the add-pair dialog.</summary>
    public Connections.ConnectionsViewModel Accounts { get; }
    private readonly IStructuredHost host;
    private readonly IDialogService dialogs;
    private string search = "", draft = "", baseline = "", output = "";
    private PairInfo? selected;

    /// <summary>Connects the pair list and inline editor to host commands, dialogs, and location actions.</summary>
    /// <param name="configured">Every configured pair, when <paramref name="host"/> lists only some (an account scope); defaults to the host's pairs.</param>
    public PairsViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external, Connections.ConnectionsViewModel accounts, Func<IReadOnlyCollection<PairInfo>>? configured = null)
    {
        this.host = host; this.dialogs = dialogs; Accounts = accounts; this.configured = configured ?? (() => host.Pairs);
        accounts.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(accounts.Options) or nameof(accounts.Names)) OnPropertyChanged(nameof(AccountOptions)); };
        NewFilesOnlineOnly = new(host, rules => rules.NewFilesOnlineOnly, (id, value) => new PairUpdate(id, NewFilesOnlineOnly: value));
        ExplorerIcon = new(host, rules => rules.DropboxIcon, (id, value) => new PairUpdate(id, DropboxIcon: value),
            new Dictionary<bool,string> { [false]=DesktopText.Get("AppName"), [true]=DesktopText.Get("Dropbox") });
        FixNames = new(host, rules => rules.FixWindowsNames switch { true=>PairUpdate.On, false=>PairUpdate.Off, null=>PairUpdate.AsApp }, (id, value) => new PairUpdate(id, FixWindowsNames: value),
            new Dictionary<string,string> { [PairUpdate.AsApp]=DesktopText.Get("FixNamesAsApp"), [PairUpdate.On]=DesktopText.Get("FixNamesOn"), [PairUpdate.Off]=DesktopText.Get("FixNamesOff") });
        // Renaming edits the card's header only; it neither opens that card's editor nor touches another card's draft.
        BeginRename = Bind(target => { if (target is PairInfo p && Pairs.FirstOrDefault(r => r.Facts.Definition.Id == p.Definition.Id) is {} row) RenameRow(row); return Task.CompletedTask; }, target => target is PairInfo);
        CancelRename = Command(() => { if (NameRow is {} row) DropTypedName(row); });
        Rename = Command(async () => { if (NameRow is {} row) await RenamePair(row); });
        Add = Bind(AddPairAsync, source => source is null or PairDef);
        ConnectAccount = Command(async () => { var reply = await Accounts.ConnectAccount(); Output = reply.IsOk() && Accounts.ReadFailure is {} failure ? failure : HostOutcomeText.Display(reply); if (reply.IsOk()) Account = HostOutcomeText.Data<AccountId>(reply)?.Id; });
        Remove = Bind(RemovePairAsync, _=>true);
        PickFile = Command(() => PickItem(dialogs.PickFile));
        BrowseLocal = Command(() => PickItem(dialogs.PickFolder, browse:true));
        PickFolder = Command(() => PickItem(dialogs.PickFolder));
        KeepOnPc = Command(() => PinItem(true),HasItem); FreeSpace = Command(() => PinItem(false),HasItem);
        KeepRoots = Bind(async target=>{ if((target as PairInfo??Selected) is {} p) await AcceptRoots(p,OptionKeys.KeepValue); },_=>true); ResetRoots=Bind(async target=>{ if((target as PairInfo??Selected) is {} p) await AcceptRoots(p,OptionKeys.FirstSyncValue); },_=>true);
        AddPreset = Command<string>(preset => {
            Draft = PairDraft.IgnoreText(PairDraft.Ignores(Draft, preset));
            ClearError();
        });
        AddRule = Command(()=>{ Draft=PairDraft.IgnoreText(PairDraft.Ignores(Draft,RuleInput)); RuleInput=""; ClearError(); });
        Save=Command(()=>SaveOnce()); Discard=Command(()=>{ if(saving!=null) return; if(Selected is {} p && PairDraft.IsUnsaved(p.Definition)) { Open(null); return; } ClearFolderDraft(); Draft=baseline; RuleInput=""; if(SelectedRow is {} row) row.PendingName=null; RenameRow(null); if(moving!=null) { moving=null; LoadTrees(selected); OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(EditsAllowed)); } });
        TogglePause=Bind(target=>(target as PairInfo??Selected) is {} p ? PausePair(p,!p.Definition.Rules.Paused) : Task.CompletedTask,_=>true);
        Sync=Bind(async target=>{ if((target as PairInfo??Selected) is {} p && await ResolveDraft()) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); },_=>true);
        Pause=Bind(value=>value is ValueTuple<PairInfo,string?> item ? PausePair(item.Item1,true,item.Item2) : PausePair(Selected,true),_=>true);
        Resume=Bind(value=>PausePair(value as PairInfo??Selected,false),_=>true);
        OpenLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenLocalFolder(p.Definition.LocalRoot); });
        CopyLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(p.Definition.LocalRoot); });
        OpenRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenDropboxFolder(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        CopyRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        SyncAll = Command(async () => { if (await ResolveDraft()) Output = await SyncAllCoordinator.RepairSyncingPairs(host,host.Pairs); });
        ClearFilters = Command(() => Search = ""); Refresh(); SelectedRow = Pairs.FirstOrDefault();
    }
    // Opens a new draft, from a template pair when one is given, once any open draft is resolved.
    private async Task AddPairAsync(object? source) {
        if (!await SelectAsync(null)) return;
        ClearError();
        if (host.UnavailableReason is {} reason) Output = reason; else { await Accounts.LoadAccounts(); if (Accounts.ReadFailure is {} failure) Output = failure; }
        await SelectAsync(PairDraft.New(source as PairDef,Accounts.Names));
    }
    // Removes the target (or selected) pair after confirmation; a host that offers to keep or drop its cloud copies asks once more.
    private async Task RemovePairAsync(object? target) { if ((target as PairInfo ?? Selected) is {} p && await ResolveDraft() && Confirm(p,"RemoveConfig")) {
        var result=await host.Call(HostMethods.PairRemove,new RemovePair(p.Definition.Id));
        if(result.Status==ApiResult.Choice && HostOutcomeText.Data<Removal>(result) is {Choices:{} choices}) {
            if (!choices.Contains("download") || !choices.Contains("now")) { Output=HostOutcomeText.ForPair(p.Definition.Name,result); return; }
            var answer=dialogs.Choose(new(DesktopText.Get("Remove"),p.Definition.Name+Environment.NewLine+DesktopText.Get("RemoveCloudCopies"),DesktopText.Get("RemoveDownload"),DesktopText.Get("Cancel"),false,DesktopText.Get("RemoveNow"), IsAlternateDestructive: true));
            if(answer==null) return;
            result=await host.Call(HostMethods.PairRemove,new RemovePair(p.Definition.Id,answer.Value?"download":"now"));
        }
        if(result.IsOk() && Selected?.Definition.Id==p.Definition.Id) await SelectAsync(null);
        if(result.IsOk()) Refresh(false); Output=HostOutcomeText.ForPair(p.Definition.Name,result); } }
    /// <summary>Filters the displayed pairs by name without changing configuration.</summary>
    public string Search
    {
        get => search;
        set => _ = Filter(value);
    }
    /// <summary>Whether a card's name box is open.</summary>
    public bool Renaming => renaming != null;
    private PairRow? renaming;
    private void RenameRow(PairRow? row) {
        if (renaming != null) renaming.IsRenaming = false;
        renaming = row; if (row != null) row.IsRenaming = true;
        OnPropertyChanged(nameof(Renaming)); OnPropertyChanged(nameof(NameDraft)); EditsChanged();
    }
    public FolderNode[] LocalTree { get; private set; } = [];
    public FolderNode[] RemoteTree { get; private set; } = [];
    private void LoadTrees(PairInfo? pair) {
        // A pair the host has not created yet lists its chosen PC folder by path and its Dropbox folder through the account, as does a pair moving to another account.
        var d = pair?.Definition; var known = d is {} saved && !PairDraft.IsUnsaved(saved) ? saved : null;
        var remote = moving ?? d; var listed = moving == null ? known : null;
        LocalTree = d is not {LocalRoot.Length: >0} ? [] : [new(this, known, "local", "", d.LocalRoot, true, root: known == null ? d.LocalRoot : null)];
        RemoteTree = remote is not {RemoteRoot.Length: >0} ? [] : [new(this, listed, SetExclusion.Remote, listed == null ? remote.RemoteRoot.Trim('/') : "", remote.RemoteRoot, true, account: remote.ConnectionId)];
        OnPropertyChanged(nameof(LocalTree)); OnPropertyChanged(nameof(RemoteTree));
    }
    private async Task Filter(string value) {
        var next=host.Pairs.FirstOrDefault(p=>Matches(p,value));
        if (selected==null || !Matches(selected,value)) {
            if(!await SelectAsync(next)) { OnPropertyChanged(nameof(Search)); return; }
        }
        if(SetProperty(ref search,value,nameof(Search))) { OnPropertyChanged(nameof(FilterActive)); Refresh(); }
    }
    internal async Task<bool> SelectAsync(PairInfo? next) {
        if(next?.Definition.Id==selected?.Definition.Id) return true;
        if(!await ResolveDraft()) { OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); return false; }
        Open(next==null ? null : host.Pairs.FirstOrDefault(p=>p.Definition.Id==next.Definition.Id) ?? (PairDraft.IsUnsaved(next.Definition) ? next : null));
        return next?.Definition.Id==selected?.Definition.Id;
    }
    private void Open(PairInfo? next) {
        ClearFolderDraft(); moving=null; RuleInput=""; PathText="";
        selected=next;
        if (SelectedRow is {} row && selected is {} latest && SamePair(row.Facts,latest)) selected=row.Facts;
        LoadDraft(selected); LoadTrees(selected); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); RenameRow(null);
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
    public sealed record RuleRow(string Title,string Subtitle,AsyncRelayCommand PrimaryCommand,bool Folder=false) {
        public string PrimaryLabel => DesktopText.Get(Folder?"SyncAgain":"Remove");
        public string PrimaryIcon => Folder?"sync":"delete";
    }
    public IEnumerable<RuleRow> IgnoreRows => IgnoreRule.ParseForEdit(Draft).Select(rule=>new RuleRow(rule.Value,DesktopText.Get(rule.Kind.ToString()),Command(()=>Draft=string.Join(';',IgnoreRule.ParseForEdit(Draft).Where(r=>r!=rule).Select(IgnoreRule.Format)))));
    public string RuleInput {get=>ruleInput;set{ if(SetProperty(ref ruleInput,value)) EditsChanged(); }}
    private string ruleInput="";
    public AsyncRelayCommand AddRule {get;}
    /// <summary>Editable ignore rules that have not necessarily been saved.</summary>
    public string Draft { get => draft; set { if(SetProperty(ref draft,value)) { OnPropertyChanged(nameof(IgnoreRows)); EditsChanged(); } } }
    /// <summary>The name typed for the card whose name box is open, else the open card; editing it does not change the pair until Rename.</summary>
    public string NameDraft { get => NameRow?.PendingName ?? (renaming?.Facts ?? Selected)?.Definition.Name ?? ""; set { if(NameRow is {} row && row.PendingName!=value) { row.PendingName=value; OnPropertyChanged(); EditsChanged(); } } }
    // The card a typed name belongs to: the one whose name box is open, else the open card.
    private PairRow? NameRow => renaming ?? SelectedRow;
    /// <summary>Updates the typed card's name independently of the ignore rules draft.</summary>
    public AsyncRelayCommand Rename {get;}
    // A saved pair is renamed at once; a new pair keeps its name until Save creates it; an empty or unchanged name reverts. False while the typed name is still unsaved.
    // Focus loss and Save both commit the name, so a rename already being sent for the card is awaited, never sent again.
    private Task<bool> RenamePair(PairRow row) {
        if (row.NameSend is {} sending) return sending;
        var run = SendName(row); if (!run.IsCompleted) row.NameSend = run;
        return run;
    }
    private async Task<bool> SendName(PairRow row) { try {
        var p = row.Facts; var name = row.PendingName ?? p.Definition.Name;
        if (PairDraft.IsUnsaved(p.Definition) && !string.IsNullOrWhiteSpace(name)) Define(p.Definition with {Name=name});
        if (PairDraft.IsUnsaved(p.Definition) || string.IsNullOrWhiteSpace(name) || name == p.Definition.Name) { DropTypedName(row); return true; }
        var result = await host.Call(HostMethods.For<PairUpdate>(),new PairUpdate(p.Definition.Id,Name:name));
        Output = HostOutcomeText.ForPair(p.Definition.Name,result);
        if (!result.IsOk() || HostOutcomeText.Data<PairDef>(result) is not {} saved) return false;
        row.Facts = row.Facts with { Definition = saved };
        if (Selected is {} current && current.Definition.Id == saved.Id) { selected = current with { Definition = saved }; OnPropertyChanged(nameof(Selected)); }
        if (row.PendingName == name) DropTypedName(row); else OnPropertyChanged(nameof(NameDraft));
        return row.PendingName == null;
    } finally { row.NameSend = null; } }
    // Drops the card's typed name and closes its name box.
    private void DropTypedName(PairRow row) { row.PendingName = null; if (renaming == row) RenameRow(null); OnPropertyChanged(nameof(NameDraft)); EditsChanged(); }
    /// <summary>Opens the given pair and turns its header name into a text box.</summary>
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
    internal void ShowRemoteFolder(FolderNode node) { RemoteTree=[node]; OnPropertyChanged(nameof(RemoteTree)); }
    /// <summary>Requests local availability of the chosen path.</summary>
    public AsyncRelayCommand KeepOnPc { get; }
    /// <summary>Requests online-only availability of the chosen path.</summary>
    public AsyncRelayCommand FreeSpace { get; }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output,value); }
    /// <summary>Opens a new unsaved pair in the pair editor; Save creates it.</summary>
    public AsyncRelayCommand Add {get;}
    /// <summary>Confirms removal of the selected pair's configuration, not its files.</summary>
    public AsyncRelayCommand Remove {get;}
    /// <summary>Confirms acceptance of the configured roots while retaining history.</summary>
    public AsyncRelayCommand KeepRoots {get;}
    /// <summary>Confirms acceptance of the configured roots with a fresh first sync.</summary>
    public AsyncRelayCommand ResetRoots {get;}
    /// <summary>Adds common rules to the draft without saving the pair.</summary>
    public AsyncRelayCommand AddPreset { get; }
    /// <summary>Apply the pending rule edits before continuing.</summary>
    public AsyncRelayCommand Save {get;}
    /// <summary>Leave the stored rules unchanged and abandon the draft.</summary>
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
    /// <summary>Resolves pending ignore edits and reports whether the requested navigation may proceed.</summary>
    public async Task<bool> ResolveDraft()
    {
        if (saving != null) return false; // a save in flight (a create is never resent) keeps the editor open
        // An unsaved pair is itself a pending edit.
        if (!(Selected is {} open && PairDraft.IsUnsaved(open.Definition)) && moving==null && !Edited) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return await SaveOnce();
        if (answer == DraftChoice.Cancel) return false;
        Discard.Execute(null); return true;
    }
    // Unsaved edits other than an account move: folders, ignore rules, the typed rule and the name.
    private bool Edited => PairDraft.HasEdits(folderDraft.Staged.Count,RuleInput,Draft,baseline,SelectedRow?.PendingName,Selected?.Definition.Name);
    private void EditsChanged() { OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip)); }
    // Every Save entry point shares the one save in flight until the host answers.
    private Task<bool>? saving;
    /// <summary>False while a save is in flight: the editor's inputs are read-only, so no edit made meanwhile is lost.</summary>
    public bool Editable => saving == null;
    private Task<bool> SaveOnce() {
        if (saving != null) return saving;
        var run = Saving(); if (!run.IsCompleted) { saving = run; OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(EditsAllowed)); } // a save that finished at once has nothing left to share
        return run;
    }
    private async Task<bool> Saving() { try { return await SaveDraft(); } finally { saving = null; OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(EditsAllowed)); } }
    private void LoadDraft(PairInfo? target) => Draft=baseline=target==null?"":PairDraft.IgnoreText(target.Definition.Rules.Ignores);
    private bool Confirm(PairInfo p,string label,SyncChoices? choices=null)=>dialogs.Confirm(new(DesktopText.Get(label),string.Join(Environment.NewLine,DesktopText.Get(label),p.Definition.Id,p.Definition.Name,p.Definition.LocalRoot,p.Definition.RemoteRoot),DesktopText.Get("ConfirmChange"),DesktopText.Get("Cancel"),true,Choices:choices));
    private void PickItem(Func<string?,string?> pick, bool browse=false) {
        if (Selected is not {} p || pick(p.Definition.LocalRoot) is not {} path || Selected?.Definition.Id!=p.Definition.Id) return;
        if (browse && PairDraft.IsUnsaved(p.Definition)) { Define(p.Definition with {LocalRoot=path}); return; }
        if (!browse) PathText = "";
        var relative=Path.GetRelativePath(p.Definition.LocalRoot,path);
        if (relative==".." || relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) || Path.IsPathRooted(relative)) throw new InvalidOperationException(ClientText.Get(ClientKey.ExplorerOutsidePair));
        relative=relative=="." ? "" : PathNames.NormalizeCommandPath(relative);
        if (browse) {
            LocalTree=[new(this,p.Definition,"local",relative,path,true)]; OnPropertyChanged(nameof(LocalTree));
        } else PathText=relative;
        ClearError();
    }
    private async Task PinItem(bool pinned) {
        if (Selected is not {} p) return;
        var path = global::SyncShark.Core.Contracts.PathNames.NormalizeCommandPath(PathText);
        await PinPath(p.Definition,path,pinned);
    }
    internal async Task PinPath(PairDef pair,string path,bool pinned) {
        var reply = await host.Call(HostMethods.ItemPin, new Pin(pair.Id, path, pinned));
        Output = HostOutcomeText.ForPair(pair.Name, reply.IsOk() ? DesktopText.Format("AvailabilityRequested",path) : HostOutcomeText.Display(reply));
        ClearError();
    }
    public bool CanPause => Selected?.Definition.Rules.Paused==false;
    private async Task PausePair(PairInfo? target,bool paused,string? duration=null) { if(target is {} p) Output=await SyncAllCoordinator.Pause(host,p,paused,duration); }
    /// <summary>Lists a folder of a saved pair; with no pair, the PC folder at an absolute path.</summary>
    internal async Task<IEnumerable<FolderChild>> Children(string? pair,string side,string path) {
        var reply=await host.Call(HostMethods.For<FolderChildren>(),new FolderChildren(pair,side,path));
        if(reply.IsOk() && HostOutcomeText.Data<FolderChild[]>(reply) is {} entries && entries.All(c=>c!=null)) return FolderPicker.Listable(entries);
        throw new InvalidDataException(HostOutcomeText.Display(reply.IsOk()?new ApiResult(ApiResult.Malformed):reply));
    }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh(bool keepSelection = true) {
        var pairs = host.Pairs;
        var rows = pairs.ToList();
        var next = rows.Find(p => p.Definition.Id == selected?.Definition.Id);
        if (keepSelection && next == null && selected != null) rows.Add(next = selected);

        bool changed = (selected == null || next == null) ? selected != next : !SamePair(selected,next);
        if (changed) {
            if (Draft == baseline && !Save.IsExecuting) LoadDraft(next);
            if (selected?.Definition.Id != next?.Definition.Id) { moving=null; RuleInput=""; PathText=""; LoadTrees(next); }
            // The trees list one pair's folders; when its account or folders change (a move, the CLI), they are listed again.
            else if (next is {} n && selected is {} s && PairDraft.RootsChanged(s.Definition, n.Definition)) LoadTrees(next);
            selected=next;
            foreach(var root in LocalTree.Concat(RemoteTree)) root.NotifyState();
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
        if(renaming!=null && !Pairs.Contains(renaming)) RenameRow(null);
        if (changed) NotifySelection();
    }
    private void NotifySelection() { ExplorerIcon.Select(selected); FixNames.Select(selected); NewFilesOnlineOnly.Select(selected); _=LoadExclusions(); OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(CanPause)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed)); }
    private static bool Matches(PairInfo pair,string text) => pair.Definition.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase);
    private static bool SamePair(PairInfo a,PairInfo b) {
        if (a == b) return true;
        var x=a.Definition.Rules; var y=b.Definition.Rules;
        return x.Exclusions.SequenceEqual(y.Exclusions) && x.Ignores.SequenceEqual(y.Ignores) && x.FirstSyncs.SequenceEqual(y.FirstSyncs) && x.Removals.SequenceEqual(y.Removals) &&
            a with { Definition=a.Definition with { Rules=x with { Exclusions=y.Exclusions, Ignores=y.Ignores, FirstSyncs=y.FirstSyncs, Removals=y.Removals } } } == b;
    }
}

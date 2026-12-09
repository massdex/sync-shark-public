using PathNames = SyncShark.Core.Contracts.PathNames;
using PairRules = SyncShark.Core.Contracts.PairRules;
using Endpoint = SyncShark.Core.Contracts.Side;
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
    private string? pendingName;
    private PairInfo? selected;
    private readonly AsyncRelayCommand chooseStorage;

    /// <summary>Connects the pair list and inline editor to host commands, dialogs, and location actions.</summary>
    public PairsViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external, Connections.ConnectionsViewModel accounts)
    {
        this.host = host; this.dialogs = dialogs; Accounts = accounts;
        accounts.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(accounts.Options) or nameof(accounts.Names)) OnPropertyChanged(nameof(AccountOptions)); };
        ExplorerIcon = new(host); FixNames = new(host);
        chooseStorage = Bind(async value => {
            if (Selected is not {} p || value is not bool choice) return;
            try {
                var result = await host.Call("pair.update",new PairUpdate(p.Definition.Id, NewFilesOnlineOnly: choice));
                Output = HostOutcomeText.ForPair(p.Definition.Name,result);
                if (Selected is {} current && current.Definition.Id == p.Definition.Id && HostOutcomeText.Data<PairDef>(result) is {} saved && result.IsOk())
                    selected = current with { Definition = saved };
            } finally { OnPropertyChanged(nameof(NewFilesOnlineOnly)); }
        }, value => Selected != null && value is bool);
        chooseStorage.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(CanChooseStorage));
        // Renaming edits the card's header only; it neither opens that card's editor nor touches another card's draft.
        BeginRename = Bind(target => { if (target is PairInfo p && Pairs.FirstOrDefault(r => r.Facts.Definition.Id == p.Definition.Id) is {} row) RenameRow(row); return Task.CompletedTask; }, target => target is PairInfo);
        CancelRename = Command(() => { pendingName = null; RenameRow(null); OnPropertyChanged(nameof(NameDraft)); });
        Rename = Command(async () => {
            if ((renaming?.Facts ?? Selected) is not {} p) return;
            var name = NameDraft;
            // A new pair keeps its name until Save creates it; an empty or unchanged name reverts.
            if (Unsaved(p.Definition) && !string.IsNullOrWhiteSpace(name)) Define(p.Definition with {Name=name});
            if (Unsaved(p.Definition) || string.IsNullOrWhiteSpace(name) || name == p.Definition.Name) { await CancelRename.ExecuteAsync(); return; }
            var result = await host.Call("pair.update",new PairUpdate(p.Definition.Id,Name:name));
            Output = HostOutcomeText.ForPair(p.Definition.Name,result);
            if (result.IsOk() && HostOutcomeText.Data<PairDef>(result) is {} saved) {
                if (Pairs.FirstOrDefault(r => r.Facts.Definition.Id == saved.Id) is {} row) row.Facts = row.Facts with { Definition = saved };
                if (Selected is {} current && current.Definition.Id == saved.Id) { selected = current with { Definition = saved }; OnPropertyChanged(nameof(Selected)); }
                if (pendingName == name) { pendingName = null; RenameRow(null); }
                OnPropertyChanged(nameof(NameDraft));
            }
        });
        Add = Bind(async source => {
            if (!await SelectAsync(null)) return;
            ClearError();
            if (host.UnavailableReason is {} reason) Output = reason; else { await Accounts.LoadAccounts(); if (Accounts.ReadFailure is {} failure) Output = failure; }
            await SelectAsync(NewPair(source as PairDef));
        }, source => source is null or PairDef);
        ConnectAccount = Command(async () => { var reply = await Accounts.ConnectAccount(); Output = reply.IsOk() && Accounts.ReadFailure is {} failure ? failure : HostOutcomeText.Display(reply); if (reply.IsOk()) Account = HostOutcomeText.Data<AccountId>(reply)?.Id; });
        Remove = Bind(async target => { if ((target as PairInfo ?? Selected) is {} p && await ResolveDraft() && Confirm(p,"RemoveConfig")) {
            var result=await host.Call("pair.remove",new RemovePair(p.Definition.Id));
            if(result.Status==ApiResult.Choice && HostOutcomeText.Data<Removal>(result) is {Choices:{} choices}) {
                if (!choices.Contains("download") || !choices.Contains("now")) { Output=HostOutcomeText.ForPair(p.Definition.Name,result); return; }
                var answer=dialogs.Choose(new(DesktopText.Get("Remove"),p.Definition.Name+Environment.NewLine+DesktopText.Get("RemoveCloudCopies"),DesktopText.Get("RemoveDownload"),DesktopText.Get("Cancel"),false,DesktopText.Get("RemoveNow"), IsAlternateDestructive: true));
                if(answer==null) return;
                result=await host.Call("pair.remove",new RemovePair(p.Definition.Id,answer.Value?"download":"now"));
            }
            if(result.IsOk() && Selected?.Definition.Id==p.Definition.Id) await SelectAsync(null);
            if(result.IsOk()) Refresh(false); Output=HostOutcomeText.ForPair(p.Definition.Name,result); } }, _=>true);
        PickFile = Command(() => PickItem(dialogs.PickFile));
        BrowseLocal = Command(() => PickItem(dialogs.PickFolder, browse:true));
        PickFolder = Command(() => PickItem(dialogs.PickFolder));
        KeepOnPc = Command(() => PinItem(true),HasItem); FreeSpace = Command(() => PinItem(false),HasItem);
        KeepRoots = Bind(target=>Roots(target as PairInfo??Selected,"keep","ConfirmKeepRoots"),_=>true); ResetRoots=Bind(target=>Roots(target as PairInfo??Selected,"first-sync","ConfirmResetRoots"),_=>true);
        AddPreset = Command<string>(preset => {
            var rules = IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(preset)).ToArray();
            Draft = string.Join(';', IgnoreRule.Normalize(rules).Select(IgnoreRule.Format));
            ClearError();
        });
        AddRule = Command(()=>{ var rules=IgnoreRule.Normalize(IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(RuleInput)).ToArray()); Draft=string.Join(';',rules.Select(IgnoreRule.Format)); RuleInput=""; ClearError(); });
        Save=Command(()=>SaveOnce()); Discard=Command(()=>{ if(saving!=null) return; if(Selected is {} p && Unsaved(p.Definition)) { Open(null); return; } ClearFolderDraft(); Draft=baseline; RuleInput=""; pendingName=null; RenameRow(null); OnPropertyChanged(nameof(NameDraft)); if(moving!=null) { moving=null; LoadTrees(selected); OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(EditsAllowed)); } });
        TogglePause=Bind(async target=>{ if((target as PairInfo??Selected) is {} p && await SelectAsync(p)) await PausePair(p,!p.Definition.Rules.Paused); },_=>true);
        Sync=Bind(async target=>{ if((target as PairInfo??Selected) is {} p && await ResolveDraft()) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); },_=>true);
        Pause=Bind(value=>value is ValueTuple<PairInfo,string?> item ? PausePair(item.Item1,true,item.Item2) : PausePair(Selected,true),_=>true);
        Resume=Bind(value=>PausePair(value as PairInfo??Selected,false),_=>true);
        OpenLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenLocalFolder(p.Definition.LocalRoot); });
        CopyLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(p.Definition.LocalRoot); });
        OpenRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenDropboxFolder(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        CopyRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        SyncAll = Command(async () => { if (await ResolveDraft()) Output = await Massdex.SyncShark.Desktop.ViewModels.SyncAll.SyncAllCoordinator.RepairSyncingPairs(host); });
        ClearFilters = Command(() => Search = ""); Refresh(); SelectedRow = Pairs.FirstOrDefault();
    }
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
        renaming = row; if (row != null) { pendingName = null; row.IsRenaming = true; }
        OnPropertyChanged(nameof(Renaming)); OnPropertyChanged(nameof(NameDraft)); EditsChanged();
    }
    public FolderNode[] LocalTree { get; private set; } = [];
    public FolderNode[] RemoteTree { get; private set; } = [];
    private void LoadTrees(PairInfo? pair) {
        // A pair the host has not created yet lists its chosen PC folder by path and its Dropbox folder through the account, as does a pair moving to another account.
        var d = pair?.Definition; var known = d is {} saved && !Unsaved(saved) ? saved : null;
        var remote = moving ?? d; var listed = moving == null ? known : null;
        LocalTree = d is not {LocalRoot.Length: >0} ? [] : [new(this, known, "local", "", d.LocalRoot, true, root: known == null ? d.LocalRoot : null)];
        RemoteTree = remote is not {RemoteRoot.Length: >0} ? [] : [new(this, listed, SetExclusion.Remote, listed == null ? remote.RemoteRoot.Trim('/') : "", remote.RemoteRoot, true, account: remote.ConnectionId)];
        OnPropertyChanged(nameof(LocalTree)); OnPropertyChanged(nameof(RemoteTree));
    }
    private async Task Filter(string value) {
        var next=host.Pairs.FirstOrDefault(p=>p.Definition.Name.Contains(value,StringComparison.CurrentCultureIgnoreCase));
        if (selected==null || !selected.Definition.Name.Contains(value,StringComparison.CurrentCultureIgnoreCase)) {
            if(!await SelectAsync(next)) { OnPropertyChanged(nameof(Search)); return; }
        }
        if(SetProperty(ref search,value,nameof(Search))) { OnPropertyChanged(nameof(FilterActive)); Refresh(); }
    }
    internal async Task<bool> SelectAsync(PairInfo? next) {
        if(next?.Definition.Id==selected?.Definition.Id) return true;
        if(!await ResolveDraft()) { OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); return false; }
        Open(next==null ? null : host.Pairs.FirstOrDefault(p=>p.Definition.Id==next.Definition.Id) ?? (Unsaved(next.Definition) ? next : null));
        return next?.Definition.Id==selected?.Definition.Id;
    }
    private void Open(PairInfo? next) {
        ClearFolderDraft(); pendingName=null; moving=null; RuleInput=""; PathText="";
        selected=next;
        if (SelectedRow is {} row && selected is {} latest && SamePair(row.Facts,latest)) selected=row.Facts;
        LoadDraft(selected); LoadTrees(selected); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); RenameRow(null);
        if(selected!=null&&!selected.Definition.Name.Contains(Search,StringComparison.CurrentCultureIgnoreCase)) Search="";
        else Refresh();
        NotifySelection();
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PairRow> Pairs { get; } = [];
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
    /// <summary>The proposed display name; editing it does not change the pair until Rename.</summary>
    public string NameDraft { get => pendingName ?? (renaming?.Facts ?? Selected)?.Definition.Name ?? ""; set { if(SetProperty(ref pendingName,value)) EditsChanged(); } }
    /// <summary>Updates the selected pair’s name independently of the ignore rules draft.</summary>
    public AsyncRelayCommand Rename {get;}
    /// <summary>Opens the given pair and turns its header name into a text box.</summary>
    public AsyncRelayCommand BeginRename {get;}
    /// <summary>Closes the header name box without renaming.</summary>
    public AsyncRelayCommand CancelRename {get;}
    public Settings.ExplorerIconPreference ExplorerIcon { get; }
    /// <summary>The open pair's automatic rename choice.</summary>
    public Settings.FixNamesPreference FixNames { get; }
    /// <summary>Whether the current pair's storage choice is ready to change.</summary>
    public bool CanChooseStorage => !chooseStorage.IsExecuting;
    /// <summary>Applies only to new Dropbox files, not existing local copies.</summary>
    public bool NewFilesOnlineOnly { get => Selected?.Definition.Rules.NewFilesOnlineOnly == true; set { if (value != NewFilesOnlineOnly) chooseStorage.Execute(value); } }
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
        if (Selected?.Definition is not {Id.Length: 0} && moving==null && !Edited) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return await SaveOnce();
        if (answer == DraftChoice.Cancel) return false;
        Discard.Execute(null); return true;
    }
    // Unsaved edits other than an account move: folders, ignore rules, the typed rule and the name.
    private bool Edited => folderDraft.Count!=0 || !string.IsNullOrWhiteSpace(RuleInput) || Draft != baseline || pendingName != null && pendingName != Selected?.Definition.Name;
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
    private async Task<bool> SaveDraft() {
        if(Selected is not {} p) return false;
        if (Unsaved(p.Definition)) { if (!await Create(p)) return false; p=Selected!; }
        else if (moving!=null) return await Move(p); // a move holds no other edits
        if (!await SaveFolders(p)) return false;
        if (pendingName != null && pendingName != p.Definition.Name) { await Rename.ExecuteAsync(); if (pendingName != null || Selected?.Definition.Id != p.Definition.Id) return false; }
        if(!string.IsNullOrWhiteSpace(RuleInput)) { await AddRule.ExecuteAsync(); if(RuleInput.Length!=0) return false; }
        if (Draft == baseline) return true;
        var submitted=Draft;
        try { var rules=IgnoreRule.Normalize(IgnoreRule.ParseForEdit(submitted)).ToArray();
            var before=IgnoreRule.Normalize(IgnoreRule.Parse(baseline)).ToList();
            var changes=before.Except(rules).Select(r=>new PairUpdate.RuleChange(r,false)).Concat(rules.Except(before).Select(r=>new PairUpdate.RuleChange(r,true))).ToArray();
            foreach (var change in changes) {
                var reply=await host.Call("pair.update",new PairUpdate(p.Definition.Id,IgnoreRuleDelta:change)); Output=HostOutcomeText.ForPair(p.Definition.Name,reply);
                if (!reply.IsOk() || Selected?.Definition.Id != p.Definition.Id) return false;
                if(change.Added) before.Add(change.Rule); else before.Remove(change.Rule);
                baseline=string.Join(';',before.Select(IgnoreRule.Format));
            }
            baseline=string.Join(';',rules.Select(IgnoreRule.Format)); if(Draft!=submitted) return false; Draft=baseline; return true;
        } catch(InvalidDataException e) { Output=HostOutcomeText.ForPair(p.Definition.Name,e.Message); return false; }
    }
    private void LoadDraft(PairInfo? target) => Draft=baseline=target==null?"":string.Join(';',target.Definition.Rules.Ignores.Select(IgnoreRule.Format));
    private bool Confirm(PairInfo p,string label,SyncChoices? choices=null)=>dialogs.Confirm(new(DesktopText.Get(label),string.Join(Environment.NewLine,DesktopText.Get(label),p.Definition.Id,p.Definition.Name,p.Definition.LocalRoot,p.Definition.RemoteRoot),DesktopText.Get("ConfirmChange"),DesktopText.Get("Cancel"),true,Choices:choices));
    private async Task Roots(PairInfo? target,string choice,string label) {
        if(target is not {} p) return;
        var choices=choice!="first-sync" ? null : p.Definition.Id==Selected?.Definition.Id ? restartChoices : new SyncChoices();
        if(!Confirm(p,label,choices)) return;
        var reply=choices==null ? await host.Call("pair.acceptRoots",new AcceptRoots(p.Definition.Id,choice)) : await host.Call("pair.acceptRoots",new AcceptRoots(p.Definition.Id,choice,choices.DiffersValue,choices.OneSide.Value));
        Output=HostOutcomeText.ForPair(p.Definition.Name,reply);
        if(ReferenceEquals(choices,restartChoices)) { restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); }
    }
    private void PickItem(Func<string?,string?> pick, bool browse=false) {
        if (Selected is not {} p || pick(p.Definition.LocalRoot) is not {} path || Selected?.Definition.Id!=p.Definition.Id) return;
        if (browse && Unsaved(p.Definition)) { Define(p.Definition with {LocalRoot=path}); return; }
        if (!browse) PathText = "";
        var relative=Path.GetRelativePath(p.Definition.LocalRoot,path);
        if (relative==".." || relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) || Path.IsPathRooted(relative)) throw new InvalidOperationException(DesktopText.Get("ExplorerOutsidePair"));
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
        var reply = await host.Call("item.pin", new Pin(pair.Id, path, pinned));
        Output = HostOutcomeText.ForPair(pair.Name, reply.IsOk() ? DesktopText.Format("AvailabilityRequested",path) : HostOutcomeText.Display(reply));
        ClearError();
    }
    public bool CanPause => Selected?.Definition.Rules.Paused==false;
    private async Task PausePair(PairInfo? target,bool paused,string? duration=null) { if(target is {} p) Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.setPaused",new SetPaused(paused,p.Definition.Id,Home.HomeViewModel.ResumeAt(duration)))); }
    internal PairDef Current(PairDef pair) => Selected?.Definition.Id == pair.Id ? Selected.Definition : host.Pairs.FirstOrDefault(p=>p.Definition.Id==pair.Id)?.Definition ?? pair;
    /// <summary>Lists a folder of a saved pair; with no pair, the PC folder at an absolute path.</summary>
    internal async Task<FolderChild[]> Children(string? pair,string side,string path) {
        var reply=await host.Call(HostMethods.For<FolderChildren>(),new FolderChildren(pair,side,path));
        if(reply.IsOk() && HostOutcomeText.Data<FolderChild[]>(reply) is {} entries && entries.All(c=>c!=null && PathNames.IsSingleSegment(c.Name))) return entries;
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
            if (selected?.Definition.Id != next?.Definition.Id) { pendingName=null; moving=null; RuleInput=""; PathText=""; LoadTrees(next); }
            // The trees list one pair's folders; when its account or folders change (a move, the CLI), they are listed again.
            else if (next is {} n && selected is {} s && (n.Definition.ConnectionId, n.Definition.LocalRoot, n.Definition.RemoteRoot) != (s.Definition.ConnectionId, s.Definition.LocalRoot, s.Definition.RemoteRoot)) LoadTrees(next);
            selected=next;
            foreach(var root in LocalTree.Concat(RemoteTree)) root.NotifyState();
        }
        var visible=rows.Where(p=>p.Definition.Id==selected?.Definition.Id || p.Definition.Name.Contains(Search,StringComparison.CurrentCultureIgnoreCase)).ToArray();
        var byId=Pairs.ToDictionary(r=>r.Facts.Definition.Id);
        for(int i=0;i<visible.Length;i++) {
            var facts=visible[i];
            if(!byId.TryGetValue(facts.Definition.Id,out var row)) Pairs.Insert(i,new(facts));
            else {
                if(Pairs[i]!=row) Pairs.Move(Pairs.IndexOf(row),i);
                if(!SamePair(row.Facts,facts)) row.Facts=facts;
            }
        }
        while(Pairs.Count>visible.Length) Pairs.RemoveAt(Pairs.Count-1);
        if (changed) NotifySelection();
    }
    private void NotifySelection() { ExplorerIcon.Select(selected); FixNames.Select(selected); _=LoadExclusions(); OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(CanPause)); OnPropertyChanged(nameof(NewFilesOnlineOnly)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed)); }
    private static bool SamePair(PairInfo a,PairInfo b) {
        if (a == b) return true;
        var x=a.Definition.Rules; var y=b.Definition.Rules;
        return x.Exclusions.SequenceEqual(y.Exclusions) && x.Ignores.SequenceEqual(y.Ignores) && x.FirstSyncs.SequenceEqual(y.FirstSyncs) && x.Removals.SequenceEqual(y.Removals) &&
            a with { Definition=a.Definition with { Rules=x with { Exclusions=y.Exclusions, Ignores=y.Ignores, FirstSyncs=y.FirstSyncs, Removals=y.Removals } } } == b;
    }
}

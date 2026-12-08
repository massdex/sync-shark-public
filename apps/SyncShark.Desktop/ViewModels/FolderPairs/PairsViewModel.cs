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
public sealed class PairsViewModel : ViewModelBase
{
    /// <summary>The account directory shared by the pair cards and the add-pair dialog.</summary>
    public Connections.ConnectionsViewModel Accounts { get; }
    private readonly IStructuredHost host;
    private readonly IDialogService dialogs;
    private string search = "", draft = "", baseline = "", output = "";
    private string? pendingName;
    private PairInfo? selected;
    private readonly AsyncRelayCommand chooseIcon, chooseStorage;

    /// <summary>Connects the pair list and inline editor to host commands, dialogs, and location actions.</summary>
    public PairsViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external, Connections.ConnectionsViewModel accounts)
    {
        this.host = host; this.dialogs = dialogs; Accounts = accounts;
        chooseIcon = PairChoice((id, choice) => new PairUpdate(id, DropboxIcon: choice), nameof(DropboxIcon));
        chooseStorage = PairChoice((id, choice) => new PairUpdate(id, NewFilesOnlineOnly: choice), nameof(NewFilesOnlineOnly));
        chooseIcon.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(CanChooseIcon));
        chooseStorage.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(CanChooseStorage));
        Rename = Command(async () => {
            if (Selected is not {} p) return;
            var name = NameDraft;
            var result = await host.Call("pair.update",new PairUpdate(p.Definition.Id,Name:name));
            Output = HostOutcomeText.ForPair(p.Definition.Name,result);
            if (result.IsOk() && Selected is {} current && current.Definition.Id == p.Definition.Id && HostOutcomeText.Data<PairDef>(result) is {} saved) {
                selected = current with { Definition = saved };
                if (pendingName == name) { pendingName = null; Renaming=false; }
                if(SelectedRow is {} row) row.Facts=selected; OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(EditorTitle)); OnPropertyChanged(nameof(NameDraft));
            }
        });
        Add = Bind(async source => {
            if (!await ResolveDraft()) return;
            ClearError();
            var dialog = new AddPairViewModel(host, dialogs, Accounts);
            await dialog.Load();
            if (source is PairDef template) {
                dialog.NameText = template.Name; dialog.LocalRoot = template.LocalRoot; dialog.DropboxPath = template.RemoteRoot;
                dialog.SelectedAccount = dialog.Accounts.Contains(template.ConnectionId) ? template.ConnectionId : null;
                dialog.SelectedFirstSync = FirstSyncOption.For(template);
            }
            if (!await SelectAsync(null)) return;
            Creation = dialog;
            dialog.CloseRequested += () => { Creation = null; Refresh(); SelectPair(dialog.CreatedPairId); };
            dialog.MarkClean();
        }, source => source is null or PairDef);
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
        PickFolder = Command(() => PickItem(dialogs.PickFolder));
        KeepOnPc = Command(() => PinItem(true),HasItem); FreeSpace = Command(() => PinItem(false),HasItem);
        KeepRoots = Bind(target=>Roots(target as PairInfo??Selected,"keep","ConfirmKeepRoots"),_=>true); ResetRoots=Bind(target=>Roots(target as PairInfo??Selected,"first-sync","ConfirmResetRoots"),_=>true);
        AddPreset = Command<string>(preset => {
            var rules = IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(preset)).ToArray();
            Draft = string.Join(';', IgnoreRule.Normalize(rules).Select(IgnoreRule.Format));
            ClearError();
        });
        AddRule = Command(()=>{ var rules=IgnoreRule.Normalize(IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(RuleInput)).ToArray()); Draft=string.Join(';',rules.Select(IgnoreRule.Format)); RuleInput=""; ClearError(); });
        Save=Command(()=>SaveDraft()); Discard=Command(()=>{ Draft=baseline; RuleInput=""; pendingName=null; Renaming=false; OnPropertyChanged(nameof(NameDraft)); });
        Live=Bind(async target=>{ if((target as PairInfo??Selected) is {} p && await SelectAsync(p)) Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.update",new PairUpdate(p.Definition.Id,!p.Definition.Enabled))); },_=>true);
        Sync=Bind(async target=>{ if((target as PairInfo??Selected) is {} p && await ResolveDraft()) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); },_=>true);
        Pause=Bind(value=>value is ValueTuple<PairInfo,string?> item ? PausePair(item.Item1,true,item.Item2) : PausePair(Selected,true),_=>true);
        Resume=Bind(value=>PausePair(value as PairInfo??Selected,false),_=>true);
        OpenLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenLocalFolder(p.Definition.LocalRoot); });
        CopyLocal = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(p.Definition.LocalRoot); });
        OpenRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.OpenDropboxFolder(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        CopyRemote = Command(value => { if ((value as PairInfo??Selected) is {} p) external.CopyText(DropboxFolderLink.Build(p.Definition.RemoteRoot)); });
        SyncAll = Command(async () => { if (await ResolveDraft()) Output = await Massdex.SyncShark.Desktop.ViewModels.SyncAll.SyncAllCoordinator.RepairEnabledPairs(host); });
        ClearFilters = Command(() => Search = ""); Refresh(); SelectedRow = Pairs.FirstOrDefault();
    }
    /// <summary>Filters the displayed pairs by name without changing configuration.</summary>
    public string Search
    {
        get => search;
        set => _ = Filter(value);
    }
    private AsyncRelayCommand PairChoice(Func<string, bool, PairUpdate> update, string property)
        => Bind(async value => {
            if (Selected is not {} p || value is not bool choice) return;
            try {
                var result = await host.Call("pair.update",update(p.Definition.Id, choice));
                Output = HostOutcomeText.ForPair(p.Definition.Name,result);
                if (Selected is {} current && current.Definition.Id == p.Definition.Id && HostOutcomeText.Data<PairDef>(result) is {} saved && result.IsOk())
                    selected = current with { Definition = saved };
            } finally { OnPropertyChanged(property); }
        }, value => Selected != null && value is bool);
    private AddPairViewModel? creation;
    public AddPairViewModel? Creation { get => creation; private set => SetProperty(ref creation, value); }
    public bool Renaming { get => renaming; set => SetProperty(ref renaming, value); }
    private bool renaming;
    internal DropboxFolderBrowser? Browser()=>Selected is {} p?new(this,host,p.Definition):null;
    public FolderNode[] LocalTree { get; private set; } = [];
    public FolderNode[] RemoteTree { get; private set; } = [];
    private void LoadTrees(PairInfo? pair) {
        LocalTree = pair == null ? [] : [new(this, pair.Definition, "local", "", pair.Definition.LocalRoot, true)];
        RemoteTree = pair == null ? [] : [new(this, pair.Definition, SetExclusion.Remote, "", pair.Definition.RemoteRoot, true)];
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
        pendingName=null; RuleInput=""; PathText="";
        selected=next==null ? null : host.Pairs.FirstOrDefault(p=>p.Definition.Id==next.Definition.Id);
        if (SelectedRow is {} row && selected is {} latest && SamePair(row.Facts,latest)) selected=row.Facts;
        LoadDraft(selected); LoadTrees(selected); Renaming=false;
        if(selected!=null&&!selected.Definition.Name.Contains(Search,StringComparison.CurrentCultureIgnoreCase)) Search="";
        else Refresh();
        NotifySelection();
        return next?.Definition.Id==selected?.Definition.Id;
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PairRow> Pairs { get; } = [];
    /// <summary>The stable list item for the open editor.</summary>
    public PairRow? SelectedRow { get => Pairs.FirstOrDefault(r=>r.Facts.Definition.Id==selected?.Definition.Id); set { if(value!=null) Selected=value.Facts; } }
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected { get => selected; set { if (value!=null && selected != value) _=SelectAsync(value); } }
    /// <summary>Opens a configured pair by host identity, including one outside the current filter.</summary>
    public void SelectPair(string? id) => Selected = host.Pairs.FirstOrDefault(pair => pair.Definition.Id == id);
    /// <summary>The name of the open editor, formatted as a heading.</summary>
    public string EditorTitle => DesktopText.Format("EditPairFormat", Selected?.Definition.Name);
    /// <summary>Readable exclusions for the selected pair, without command output.</summary>
    public IEnumerable<RuleRow> ExcludedPaths => Selected is {} p ? p.Definition.Rules.Exclusions.Select(rule => new RuleRow(rule.Path, DesktopText.SideName(rule.Side), Command(async ()=>{
        if(await WriteExclusion(p.Definition,rule.Path,rule.Side==Endpoint.Local?"local":SetExclusion.Remote,false)) { Output=HostOutcomeText.ForPair(p.Definition.Name,new ApiResult(ApiResult.Ok)); foreach(var root in LocalTree.Concat(RemoteTree)) root.NotifyState(); }
    }))) : [];
    public sealed record RuleRow(string Title,string Subtitle,AsyncRelayCommand PrimaryCommand) {
        public string PrimaryLabel => DesktopText.Get("Remove");
        public string PrimaryIcon => "delete";
    }
    public IEnumerable<RuleRow> IgnoreRows => IgnoreRule.ParseForEdit(Draft).Select(rule=>new RuleRow(rule.Value,DesktopText.Get(rule.Kind.ToString()),Command(()=>Draft=string.Join(';',IgnoreRule.ParseForEdit(Draft).Where(r=>r!=rule).Select(IgnoreRule.Format)))));
    public string RuleInput {get=>ruleInput;set=>SetProperty(ref ruleInput,value);}
    private string ruleInput="";
    public AsyncRelayCommand AddRule {get;}
    /// <summary>Editable ignore rules that have not necessarily been saved.</summary>
    public string Draft { get => draft; set { if(SetProperty(ref draft,value)) OnPropertyChanged(nameof(IgnoreRows)); } }
    /// <summary>The proposed display name; editing it does not change the pair until Rename.</summary>
    public string NameDraft { get => pendingName ?? Selected?.Definition.Name ?? ""; set => SetProperty(ref pendingName,value); }
    /// <summary>Updates the selected pair’s name independently of the ignore rules draft.</summary>
    public AsyncRelayCommand Rename {get;}
    /// <summary>Available Explorer icons for the selected pair.</summary>
    public IReadOnlyDictionary<bool,string> ExplorerIcons { get; } = new Dictionary<bool,string> { [false] = DesktopText.Get("AppName"), [true] = DesktopText.Get("Dropbox") };
    /// <summary>Whether another icon selection can be saved.</summary>
    public IReadOnlyCollection<PairInfo> IconPairs=>host.Pairs;
    public string? IconPairId {get=>Selected?.Definition.Id;set {if(value!=null)SelectPair(value);}}
    public bool CanChooseIcon => Selected!=null && !chooseIcon.IsExecuting;
    /// <summary>Changes Explorer presentation immediately, independently of the ignore editor.</summary>
    public bool DropboxIcon { get => Selected?.Definition.Rules.DropboxIcon == true; set { if (value != DropboxIcon) chooseIcon.Execute(value); } }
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
    /// <summary>Requests local availability of the chosen path.</summary>
    public AsyncRelayCommand KeepOnPc { get; }
    /// <summary>Requests online-only availability of the chosen path.</summary>
    public AsyncRelayCommand FreeSpace { get; }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output,value); }
    /// <summary>Opens the Add dialog and selects the created pair after success.</summary>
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
    public AsyncRelayCommand Live {get;}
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
    /// <summary>Runs Repair for enabled pairs after resolving pending edits.</summary>
    public AsyncRelayCommand SyncAll { get; }
    public bool FilterActive => Search.Length!=0;
    /// <summary>Clears the name filter without changing pair configuration.</summary>
    public AsyncRelayCommand ClearFilters {get;}
    /// <summary>Resolves pending ignore edits and reports whether the requested navigation may proceed.</summary>
    public async Task<bool> ResolveDraft()
    {
        if (Creation is {} add) {
            if (!add.TryClose()) return false;
            if (add.IsDirty) {
                var choice = dialogs.ResolveDraft();
                if (choice == DraftChoice.Cancel) return false;
                if (choice == DraftChoice.Save) { await add.CreateCommand.ExecuteAsync(); return add.Created; }
            }
            Creation = null;
        }
        if (string.IsNullOrWhiteSpace(RuleInput) && Draft == baseline && (pendingName == null || pendingName == Selected?.Definition.Name)) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return await SaveDraft();
        if (answer == DraftChoice.Cancel) return false;
        Discard.Execute(null); return true;
    }
    private async Task<bool> SaveDraft() {
        if(Selected is not {} p) return false;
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
    private bool Confirm(PairInfo p,string label,string? rule=null)=>dialogs.Confirm(new(DesktopText.Get(label),string.Join(Environment.NewLine,DesktopText.Get(label),p.Definition.Id,p.Definition.Name,p.Definition.LocalRoot,p.Definition.RemoteRoot)+(rule==null?"":Environment.NewLine+rule),DesktopText.Get("ConfirmChange"),DesktopText.Get("Cancel"),true));
    /// <summary>The selected pair’s first-sync rule as shown in the pair editor.</summary>
    public string? FirstSyncText => Selected is {} pair ? FirstSyncOption.For(pair.Definition).Text : null;

    private async Task Roots(PairInfo? target,string choice,string label) { if(target is {} p && Confirm(p,label,choice=="first-sync" ? FirstSyncOption.For(p.Definition).Text : null)) Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.acceptRoots",new AcceptRoots(p.Definition.Id,choice))); }
    private void PickItem(Func<string?,string?> pick) {
        if (Selected is not {} p || pick(p.Definition.LocalRoot) is not {} path || Selected?.Definition.Id!=p.Definition.Id) return;
        PathText = "";
        var relative=Path.GetRelativePath(p.Definition.LocalRoot,path);
        if(relative!=".") PathText=PathNames.NormalizeCommandPath(relative);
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
    internal async Task<FolderChild[]> Children(PairDef pair,string side,string path) {
        var reply=await host.Call(HostMethods.For<FolderChildren>(),new FolderChildren(pair.Id,side,path));
        if(reply.IsOk() && HostOutcomeText.Data<FolderChild[]>(reply) is {} entries && entries.All(c=>c!=null && PathNames.IsSingleSegment(c.Name))) return entries;
        throw new InvalidDataException(HostOutcomeText.Display(reply.IsOk()?new ApiResult(ApiResult.Malformed):reply));
    }
    private async Task<bool> WriteExclusion(PairDef pair,string target,string endpoint,bool exclude) {
        var reply=await host.Call("pair.setExclusion",new SetExclusion(pair.Id,endpoint,target,exclude));
        if (!reply.IsOk()) { Output=HostOutcomeText.ForPair(pair.Name,reply); return false; }
        if (Selected is {} current && current.Definition.Id==pair.Id) {
            var rules=HostOutcomeText.Data<PairRules>(reply) ?? host.Pairs.FirstOrDefault(p=>p.Definition.Id==pair.Id)?.Definition.Rules;
            if (rules!=null) { selected=current with {Definition=current.Definition with {Rules=rules}}; OnPropertyChanged(nameof(ExcludedPaths)); }
        }
        return true;
    }
    internal async Task SetIncluded(PairDef pair,string side,string path,bool included) {
        var exclusions=Current(pair).Rules.Exclusions;
        try {
        path=PathNames.NormalizeCommandPath(path);
        if (!included) { if(!await WriteExclusion(pair,path,side,true)) return; }
        else {
            var chain=PathNames.Ancestors(path).Reverse().Append(path).ToArray();
            var first=Array.FindIndex(chain,parent=>exclusions.Any(rule=>PathNames.Same(rule.Path,parent)));
            if(first<0) { foreach(var rule in exclusions.Where(r=>PathNames.IsUnderKey(PathNames.Key(r.Path),PathNames.Key(path)))) if(!await WriteExclusion(pair,rule.Path,rule.Side==Endpoint.Local?"local":SetExclusion.Remote,false)) return; }
            // Keep all covering exclusions until every sibling at every affected level is protected.
            for(var i=first;i>=0 && i<chain.Length-1;i++) {
                var parent=chain[i]; var lists=await Task.WhenAll(Children(pair,"local",parent),Children(pair,SetExclusion.Remote,parent));
                var names=lists.SelectMany(list=>list).Select(c=>c.Name).Distinct(PathNames.Comparer).ToArray();
                if (!names.Any(n=>PathNames.Same(n,PathNames.Name(chain[i+1])))) { Output=HostOutcomeText.ForPair(pair.Name,new ApiResult(ApiResult.Stale)); return; }
                foreach(var name in names.Where(n=>!PathNames.Same(n,PathNames.Name(chain[i+1])))) if(!await WriteExclusion(pair,PathNames.Child(parent,name),side,true)) return;
            }
            foreach(var parent in chain.Reverse()) foreach(var rule in exclusions.Where(r=>PathNames.Same(r.Path,parent)))
                if(!await WriteExclusion(pair,rule.Path,rule.Side==Endpoint.Local?"local":SetExclusion.Remote,false)) return;
        }
        Output=HostOutcomeText.ForPair(pair.Name,new ApiResult(ApiResult.Ok));
        } catch(Exception e) when(e is ArgumentException or IOException or InvalidDataException or System.Text.Json.JsonException) { Output=HostOutcomeText.ForPair(pair.Name,e.Message); } finally { foreach(var root in LocalTree.Concat(RemoteTree)) root.NotifyState(); }
    }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh(bool keepSelection = true) {
        var rows = host.Pairs.ToList();
        var next = rows.Find(p => p.Definition.Id == selected?.Definition.Id);
        if (keepSelection && next == null && selected != null) rows.Add(next = selected);

        bool changed = (selected == null || next == null) ? selected != next : !SamePair(selected,next);
        if (changed) {
            if (Draft == baseline && !Save.IsExecuting) LoadDraft(next);
            if (selected?.Definition.Id != next?.Definition.Id) { pendingName=null; RuleInput=""; PathText=""; LoadTrees(next); }
            selected=next;
            foreach(var root in LocalTree.Concat(RemoteTree)) root.NotifyState();
        }
        var visible=rows.Where(p=>p.Definition.Name.Contains(Search,StringComparison.CurrentCultureIgnoreCase)).ToArray();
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
        OnPropertyChanged(nameof(IconPairs));
        if (changed) NotifySelection();
    }
    private void NotifySelection() { OnPropertyChanged(nameof(IconPairId)); OnPropertyChanged(nameof(CanChooseIcon)); OnPropertyChanged(nameof(SelectedRow)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(CanPause)); OnPropertyChanged(nameof(FirstSyncText)); OnPropertyChanged(nameof(DropboxIcon)); OnPropertyChanged(nameof(NewFilesOnlineOnly)); OnPropertyChanged(nameof(EditorTitle)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(ExcludedPaths)); }
    private static bool SamePair(PairInfo a,PairInfo b) {
        if (a == b) return true;
        var x=a.Definition.Rules; var y=b.Definition.Rules;
        return x.Exclusions.SequenceEqual(y.Exclusions) && x.Ignores.SequenceEqual(y.Ignores) &&
            a with { Definition=a.Definition with { Rules=x with { Exclusions=y.Exclusions, Ignores=y.Ignores } } } == b;
    }
}

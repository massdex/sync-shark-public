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
    private readonly IStructuredHost host;
    private readonly IDialogService dialogs;
    private string search = "", draft = "", baseline = "", output = "";
    private string? pendingName;
    private PairInfo? selected;
    private readonly AsyncRelayCommand chooseIcon, chooseStorage;

    /// <summary>Connects the pair list and inline editor to host commands, dialogs, and location actions.</summary>
    public PairsViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external, Connections.ConnectionsViewModel accounts)
    {
        this.host = host; this.dialogs = dialogs;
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
                if (pendingName == name) pendingName = null;
                OnPropertyChanged(nameof(Pairs)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(EditorTitle)); OnPropertyChanged(nameof(NameDraft));
            }
        });
        Add = Bind(async source => {
            if (!await ResolveDraft()) return;
            ClearError();
            var dialog = new AddPairViewModel(host, dialogs, accounts);
            await dialog.Load();
            if (source is PairDef template) {
                dialog.NameText = template.Name; dialog.LocalRoot = template.LocalRoot; dialog.DropboxPath = template.RemoteRoot;
                dialog.SelectedAccount = dialog.Accounts.Contains(template.ConnectionId) ? template.ConnectionId : null;
                dialog.SelectedFirstSync = FirstSyncOption.For(template);
            }
            dialogs.ShowAddPair(dialog);
            if (dialog.CreatedPairId is not {} id) return;
            OnPropertyChanged(nameof(Pairs));
            SelectPair(id);
        }, source => source is null or PairDef);
        Remove = Command(async () => { if (Selected is {} p && await ResolveDraft() && Confirm(p,"RemoveConfig")) {
            var result=await host.Call("pair.remove",new RemovePair(p.Definition.Id));
            if(result.Status==ApiResult.Choice && HostOutcomeText.Data<Removal>(result) is {Choices:{} choices}) {
                if (!choices.Contains("download") || !choices.Contains("now")) { Output=HostOutcomeText.ForPair(p.Definition.Name,result); return; }
                var answer=dialogs.Choose(new(DesktopText.Get("Remove"),p.Definition.Name+Environment.NewLine+DesktopText.Get("RemoveCloudCopies"),DesktopText.Get("RemoveDownload"),DesktopText.Get("Cancel"),false,DesktopText.Get("RemoveNow")));
                if(answer==null) return;
                result=await host.Call("pair.remove",new RemovePair(p.Definition.Id,answer.Value?"download":"now"));
            }
            Output=HostOutcomeText.ForPair(p.Definition.Name,result); } });
        PickFile = Command(() => PickItem(dialogs.PickFile));
        PickFolder = Command(() => PickItem(dialogs.PickFolder));
        KeepOnPc = Command(() => PinItem(true)); FreeSpace = Command(() => PinItem(false));
        KeepRoots = Command(()=>Roots("keep","ConfirmKeepRoots")); ResetRoots=Command(()=>Roots("first-sync","ConfirmResetRoots"));
        Exclude=Command(()=>Exclusion(true)); Include=Command(()=>Exclusion(false));
        AddPreset = Command<string>(preset => {
            var rules = IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(preset)).ToArray();
            Draft = string.Join(';', IgnoreRule.Normalize(rules).Select(IgnoreRule.Format));
            ClearError();
        });
        Save=Command(()=>SaveDraft()); Discard=Command(()=>Draft=baseline);
        Live=Bind(async target=>{ if((target as PairInfo??Selected) is {} p && await SelectAsync(p)) Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.update",new PairUpdate(p.Definition.Id,!p.Definition.Enabled))); },_=>true);
        Sync=Command(async ()=>{ if(Selected is {} p && await ResolveDraft()) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); });
        Pause=Command(()=>PausePair(true)); Resume=Command(()=>PausePair(false));
        OpenLocal = Command(() => { if (Selected != null) external.OpenLocalFolder(Selected.Definition.LocalRoot); });
        CopyLocal = Command(() => { if (Selected != null) external.CopyText(Selected.Definition.LocalRoot); });
        OpenRemote = Command(() => { if (Selected != null) external.OpenDropboxFolder(DropboxFolderLink.Build(Selected.Definition.RemoteRoot)); });
        CopyRemote = Command(() => { if (Selected != null) external.CopyText(DropboxFolderLink.Build(Selected.Definition.RemoteRoot)); });
        SyncAll = Command(async () => { if (await ResolveDraft()) Output = await Massdex.SyncShark.Desktop.ViewModels.SyncAll.SyncAllCoordinator.RepairEnabledPairs(host); });
        Clear = Command(() => Search = ""); Selected = host.Pairs.FirstOrDefault();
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
    private async Task Filter(string value) {
        var next=host.Pairs.FirstOrDefault(p=>p.Definition.Name.Contains(value,StringComparison.CurrentCultureIgnoreCase));
        if (selected==null || !selected.Definition.Name.Contains(value,StringComparison.CurrentCultureIgnoreCase)) {
            if(!await SelectAsync(next)) { OnPropertyChanged(nameof(Search)); return; }
        }
        if(SetProperty(ref search,value,nameof(Search))) OnPropertyChanged(nameof(Pairs));
    }
    internal async Task<bool> SelectAsync(PairInfo? next) {
        if(next?.Definition.Id!=selected?.Definition.Id) {
            if(!await ResolveDraft()) { OnPropertyChanged(nameof(Selected)); return false; }
            pendingName=null; PathText="";
            selected=next==null?null:host.Pairs.FirstOrDefault(p=>p.Definition.Id==next.Definition.Id);
            LoadDraft(selected);
            if(selected!=null&&!Pairs.Contains(selected)) Search="";
        }
        OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(FirstSyncText)); OnPropertyChanged(nameof(DropboxIcon)); OnPropertyChanged(nameof(NewFilesOnlineOnly)); OnPropertyChanged(nameof(EditorTitle)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(ExcludedPaths));
        return next?.Definition.Id==selected?.Definition.Id;
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IEnumerable<PairInfo> Pairs => host.Pairs.Select(p => selected is {} current && current.Definition.Id == p.Definition.Id ? current : p).Where(p => p.Definition.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected { get => selected; set { if (selected != value) _=SelectAsync(value); } }
    /// <summary>Opens a configured pair by host identity, including one outside the current filter.</summary>
    public void SelectPair(string? id) => Selected = host.Pairs.FirstOrDefault(pair => pair.Definition.Id == id);
    /// <summary>The name of the open editor, formatted as a heading.</summary>
    public string EditorTitle => DesktopText.Format("EditPairFormat", Selected?.Definition.Name);
    /// <summary>Readable exclusions for the selected pair, without command output.</summary>
    public IEnumerable<string> ExcludedPaths => Selected?.Definition.Rules.Exclusions.Select(x => DesktopText.Format("EndpointPathFormat", x.Side, x.Path)) ?? Enumerable.Empty<string>();
    /// <summary>Editable ignore rules that have not necessarily been saved.</summary>
    public string Draft { get => draft; set => SetProperty(ref draft,value); }
    /// <summary>The proposed display name; editing it does not change the pair until Rename.</summary>
    public string NameDraft { get => pendingName ?? Selected?.Definition.Name ?? ""; set => SetProperty(ref pendingName,value); }
    /// <summary>Updates the selected pair’s name independently of the ignore rules draft.</summary>
    public AsyncRelayCommand Rename {get;}
    /// <summary>Available Explorer icons for the selected pair.</summary>
    public IReadOnlyDictionary<bool,string> ExplorerIcons { get; } = new Dictionary<bool,string> { [false] = DesktopText.Get("AppName"), [true] = DesktopText.Get("Dropbox") };
    /// <summary>Whether another icon selection can be saved.</summary>
    public bool CanChooseIcon => !chooseIcon.IsExecuting;
    /// <summary>Changes Explorer presentation immediately, independently of the ignore editor.</summary>
    public bool DropboxIcon { get => Selected?.Definition.Rules.DropboxIcon == true; set { if (value != DropboxIcon) chooseIcon.Execute(value); } }
    /// <summary>Whether the current pair's storage choice is ready to change.</summary>
    public bool CanChooseStorage => !chooseStorage.IsExecuting;
    /// <summary>Applies only to new Dropbox files, not existing local copies.</summary>
    public bool NewFilesOnlineOnly { get => Selected?.Definition.Rules.NewFilesOnlineOnly == true; set { if (value != NewFilesOnlineOnly) chooseStorage.Execute(value); } }
    /// <summary>The relative path used for the next exclusion or inclusion.</summary>
    public string PathText { get => pathText; set => SetProperty(ref pathText, value); }
    private string pathText = "";
    /// <summary>Selects an existing file within this pair.</summary>
    public AsyncRelayCommand PickFile { get; }
    /// <summary>Selects a folder within this pair.</summary>
    public AsyncRelayCommand PickFolder { get; }
    /// <summary>Requests local availability of the chosen path.</summary>
    public AsyncRelayCommand KeepOnPc { get; }
    /// <summary>Requests online-only availability of the chosen path.</summary>
    public AsyncRelayCommand FreeSpace { get; }
    /// <summary>The selected endpoint for a pair-editor exclusion or inclusion.</summary>
    public string Side { get; set; } = "local";
    /// <summary>The local and Dropbox endpoints offered to the rules editor.</summary>
    public string[] Sides { get; } = { "local", "dropbox" };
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
    /// <summary>Excludes the selected path on the chosen side without deleting copies.</summary>
    public AsyncRelayCommand Exclude {get;}
    /// <summary>Removes the chosen side and path from the pair's exclusion rules.</summary>
    public AsyncRelayCommand Include {get;}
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
    /// <summary>Clears the name filter without changing pair configuration.</summary>
    public AsyncRelayCommand Clear {get;}
    /// <summary>Resolves pending ignore edits and reports whether the requested navigation may proceed.</summary>
    public async Task<bool> ResolveDraft()
    {
        if (Draft == baseline) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return await SaveDraft();
        if (answer == DraftChoice.Cancel) return false;
        Draft = baseline; return true;
    }
    private async Task<bool> SaveDraft() {
        if(Selected is not {} p) return false;
        if (Draft == baseline) return true;
        var submitted=Draft;
        try { var rules=IgnoreRule.Normalize(IgnoreRule.ParseForEdit(submitted)).ToArray();
            var reply=await host.Call("pair.update",new PairUpdate(p.Definition.Id,Ignores:rules)); Output=HostOutcomeText.ForPair(p.Definition.Name,reply);
            if(!reply.IsOk()) return false; if(Selected?.Definition.Id!=p.Definition.Id) return false; baseline=string.Join(';',rules.Select(IgnoreRule.Format)); if(Draft!=submitted) return false; Draft=baseline; return true;
        } catch(InvalidDataException e) { Output=HostOutcomeText.ForPair(p.Definition.Name,e.Message); return false; }
    }
    private void LoadDraft(PairInfo? target) => Draft=baseline=target==null?"":string.Join(';',target.Definition.Rules.Ignores.Select(IgnoreRule.Format));
    private bool Confirm(PairInfo p,string label,string? rule=null)=>dialogs.Confirm(new(DesktopText.Get(label),string.Join(Environment.NewLine,DesktopText.Get(label),p.Definition.Id,p.Definition.Name,p.Definition.LocalRoot,p.Definition.RemoteRoot)+(rule==null?"":Environment.NewLine+rule),DesktopText.Get("ConfirmChange"),DesktopText.Get("Cancel"),true));
    /// <summary>The selected pair’s first-sync rule as shown in the pair editor.</summary>
    public string? FirstSyncText => Selected is {} pair ? FirstSyncOption.For(pair.Definition).Text : null;

    private async Task Roots(string choice,string label) { if(Selected is {} p && Confirm(p,label,choice=="first-sync" ? FirstSyncOption.For(p.Definition).Text : null)) Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.acceptRoots",new AcceptRoots(p.Definition.Id,choice))); }
    private void PickItem(Func<string?,string?> pick) {
        if (Selected is not {} p || pick(p.Definition.LocalRoot) is not {} path) return;
        PathText = "";
        PathText = global::SyncShark.Core.Contracts.PathNames.NormalizeCommandPath(Path.GetRelativePath(p.Definition.LocalRoot, path));
        ClearError();
    }
    private async Task PinItem(bool pinned) {
        if (Selected is not {} p) return;
        var path = global::SyncShark.Core.Contracts.PathNames.NormalizeCommandPath(PathText);
        var reply = await host.Call("item.pin", new Pin(p.Definition.Id, path, pinned));
        Output = HostOutcomeText.ForPair(p.Definition.Name, reply.IsOk() ? DesktopText.Format("AvailabilityRequested",path) : HostOutcomeText.Display(reply));
        ClearError();
    }
    private async Task PausePair(bool paused) { if(Selected is {} p) Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.setPaused",new SetPaused(paused,p.Definition.Id))); }
    private async Task Exclusion(bool excluded) { if(Selected is {} p) { Output=HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.setExclusion",new SetExclusion(p.Definition.Id,Side=="dropbox"?SetExclusion.Remote:"local",PathText,excluded))); Refresh(); } }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh() { var next=host.Pairs.FirstOrDefault(p=>p.Definition.Id==selected?.Definition.Id)??host.Pairs.FirstOrDefault(); if (!ReferenceEquals(next,selected)) { if(Draft==baseline) LoadDraft(next); if(selected?.Definition.Id!=next?.Definition.Id && Draft!=baseline) return; if(selected?.Definition.Id!=next?.Definition.Id) { pendingName=null; PathText=""; } selected=next; } OnPropertyChanged(nameof(Pairs)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(FirstSyncText)); OnPropertyChanged(nameof(DropboxIcon)); OnPropertyChanged(nameof(NewFilesOnlineOnly)); OnPropertyChanged(nameof(EditorTitle)); OnPropertyChanged(nameof(NameDraft)); OnPropertyChanged(nameof(ExcludedPaths)); }
}

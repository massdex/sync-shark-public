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
    private ReleasedPair? selected;
    private readonly AsyncRelayCommand selectPair;
    /// <summary>Connects the pair list and inline editor to host commands, dialogs, and location actions.</summary>
    public PairsViewModel(IStructuredHost host, IDialogService dialogs, IExternalActions external, Connections.ConnectionsViewModel accounts)
    {
        this.host = host; this.dialogs = dialogs;
        selectPair = Command(value => {
            var next = (ReleasedPair?)value;
            if (ResolveDraft() && LoadDraft(next))
            {
                selected = next;
                if (next != null && !Pairs.Contains(next)) Search = string.Empty;
            }
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(EditorTitle));
            OnPropertyChanged(nameof(ExcludedPaths));
        });
        Add = Command(() => {
            if (!ResolveDraft()) return;
            ClearError();
            var dialog = new AddPairViewModel(host, dialogs, accounts);
            dialog.Load();
            dialogs.ShowAddPair(dialog);
            if (dialog.CreatedPairId is not {} id) return;
            OnPropertyChanged(nameof(Pairs));
            SelectPair(id);
        });
        Remove = Command(() => ConfirmThen("pairs remove", "RemoveConfig"));
        KeepRoots = Command(() => ConfirmThen("pairs root", "ConfirmKeepRoots", ("--choice","keep")));
        ResetRoots = Command(() => ConfirmThen("pairs root", "ConfirmResetRoots", ("--choice","first-sync")));
        Exclude = Command(() => Send("pairs exclude", ("--rel",PathText),("--side",Side)));
        Include = Command(() => Send("pairs include", ("--rel",PathText),("--side",Side)));
        Save = Command(() => SaveDraft()); Discard = Command(() => Draft = baseline);
        Live = Command(() => Send(Selected?.Enabled == true ? "pairs disable" : "pairs enable"));
        Sync = Command(() => { if (ResolveDraft()) Send("repair"); });
        Pause = Command(() => Send("pause")); Resume = Command(() => Send("resume"));
        OpenLocal = Command(() => { if (Selected != null) external.OpenLocalFolder(Selected.Local); });
        CopyLocal = Command(() => { if (Selected != null) external.CopyText(Selected.Local); });
        OpenRemote = Command(() => { if (Selected != null) external.OpenDropboxFolder(DropboxFolderLink.Build(Selected.Remote)); });
        CopyRemote = Command(() => { if (Selected != null) external.CopyText(DropboxFolderLink.Build(Selected.Remote)); });
        SyncAll = Command(() => { if (ResolveDraft()) Output = Massdex.SyncShark.Desktop.ViewModels.SyncAll.SyncAllCoordinator.RepairEnabledPairs(host); });
        Clear = Command(() => Search = ""); Selected = host.Pairs.FirstOrDefault();
    }
    /// <summary>Filters the displayed pairs by name without changing configuration.</summary>
    public string Search
    {
        get => search;
        set
        {
            if (Selected is {} previous && !previous.Name.Contains(value, StringComparison.CurrentCultureIgnoreCase))
            {
                Selected = host.Pairs.FirstOrDefault(item => item.Name.Contains(value, StringComparison.CurrentCultureIgnoreCase));
                if (Selected == previous) { OnPropertyChanged(nameof(Search)); return; }
            }
            if (SetProperty(ref search, value))
            {
                OnPropertyChanged(nameof(Pairs));
                if (Selected == null) Selected = Pairs.FirstOrDefault();
            }
        }
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IEnumerable<ReleasedPair> Pairs => host.Pairs.Where(p => p.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
    /// <summary>The currently selected target for the page's commands.</summary>
    public ReleasedPair? Selected { get => selected; set { if (selected == value) return; selectPair.Execute(value); } }
    /// <summary>Opens a configured pair by host identity, including one outside the current filter.</summary>
    public void SelectPair(string? id) => Selected = host.Pairs.FirstOrDefault(pair => pair.Id == id);
    /// <summary>The name of the open editor, formatted as a heading.</summary>
    public string EditorTitle => DesktopText.Format("EditPairFormat", Selected?.Name);
    /// <summary>Readable exclusions for the selected pair, without command output.</summary>
    public IEnumerable<string> ExcludedPaths => Selected?.Exclusions.Select(x => DesktopText.Format("EndpointPathFormat", x.Side, x.Path)) ?? Enumerable.Empty<string>();
    /// <summary>Editable ignore rules that have not necessarily been saved.</summary>
    public string Draft { get => draft; set => SetProperty(ref draft,value); }
    /// <summary>The relative path used for the next exclusion or inclusion.</summary>
    public string PathText { get; set; } = "";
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
    public bool ResolveDraft()
    {
        if (Draft == baseline) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return SaveDraft();
        if (answer == DraftChoice.Cancel) return false;
        Draft = baseline; return true;
    }
    private bool SaveDraft() { if (!Send("ignores set",("--rules",Draft))) return false; return LoadDraft(Selected); }
    private bool LoadDraft(ReleasedPair? target)
    {
        if (target == null) { Draft = baseline = ""; return true; }
        var reply = host.ForPair("ignores list", target.Id);
        Output = HostOutcomeText.Display(reply);
        if (reply.Succeeded) Draft = baseline = target.Rules;
        return reply.Succeeded;
    }
    private void ConfirmThen(string cmd,string label,params (string,string)[] args)
    {
        if (Selected is not {} p || !dialogs.Confirm(new(DesktopText.Get(label), string.Join(Environment.NewLine,DesktopText.Get(label),p.Id,p.Name,p.Local,p.Remote),DesktopText.Get("ConfirmChange"),DesktopText.Get("Cancel"),true))) return;
        if (Send(cmd,args) && cmd == "pairs remove") { Draft = baseline = ""; Selected = Pairs.FirstOrDefault(); }
    }
    private bool Send(string cmd, params (string,string)[] args) { if (Selected == null) return false; var r = host.ForPair(cmd, Selected.Id, args); Output = HostOutcomeText.Display(r); if (r.Succeeded) Refresh(); return r.Succeeded; }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh() { OnPropertyChanged(nameof(Pairs)); OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(EditorTitle)); OnPropertyChanged(nameof(ExcludedPaths)); }
}

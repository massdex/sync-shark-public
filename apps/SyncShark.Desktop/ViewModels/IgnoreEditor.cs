using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using RuleRow = Massdex.SyncShark.Desktop.ViewModels.FolderPairs.PairsViewModel.RuleRow;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Edits one list of ignore rules: its draft, the picked kind and typed name, the common rules, its rows and its one Save.</summary>
public class IgnoreEditor : ViewModelBase
{
    private protected readonly IDialogService dialogs;
    private string ruleInput = "";
    private IgnoreRule.KindName ruleKind = PairDraft.RuleKinds[0].Key;
    private IReadOnlyList<IgnoreRule> draft = [], inherited = [];
    internal IgnoreEditor(IDialogService dialogs)
    {
        this.dialogs = dialogs;
        AddPreset = Command<string>(preset => Add([.. IgnoreRule.Parse(preset)]));
        AddRule = Command(() =>
        {
            try
            {
                Add(Typed);
                RuleInput = "";
            }
            catch (InvalidDataException e) { ErrorMessage = e.Message; }
        });
    }
    private void Add(params IgnoreRule[] rules)
    {
        Draft = PairDraft.Ignores(Draft, rules);
        ClearError();
    }
    /// <summary>Edits the rules for all pairs, with a Save of their own; <paramref name="send"/> sends a change of the app settings.</summary>
    internal IgnoreEditor(IDialogService dialogs, Func<HostSettings, Task<ApiResult>> send) : this(dialogs)
    {
        SaveList = Command(async () =>
        {
            if (!ConfirmRemoval(null, ClientKey.RemoveGlobalRulesHint)) return;
            await SaveRules(null, () => true,
                rules => PairDraft.IgnoreEdit("", Baseline, rules) is { } edit ? send(new(Ignores: edit.Ignores, OriginalIgnores: edit.OriginalIgnores)) : null,
                reply => ApiExchange.Optional<global::SyncShark.Core.Contracts.AppSettings>(reply)?.Ignores);
            EditsChanged();
        }, () => ListEdited);
        DiscardList = Command(() =>
        {
            Draft = Baseline;
            RuleInput = "";
        }, () => ListEdited);
    }
    /// <summary>Saves the rules for all pairs; null for the rules of a pair, which are part of the pair's own Save.</summary>
    public AsyncRelayCommand? SaveList { get; }
    /// <summary>Drops the unsaved edits of the rules for all pairs; null for the rules of a pair.</summary>
    public AsyncRelayCommand? DiscardList { get; }
    internal bool ListEdited => !Draft.SequenceEqual(Baseline) || !string.IsNullOrWhiteSpace(RuleInput);
    /// <summary>Adds common rules to the draft without saving.</summary>
    public AsyncRelayCommand AddPreset { get; }
    /// <summary>Adds the typed rule to the draft without saving.</summary>
    public AsyncRelayCommand AddRule {get;}
    /// <summary>Rules that hold here from Settings, as the host saved them.</summary>
    public IReadOnlyList<IgnoreRule> Inherited
    {
        get => inherited;
        set
        {
            if (inherited.SequenceEqual(value)) return;
            inherited = value;
            RowsChanged();
        }
    }
    /// <summary>The inherited rules the draft does not repeat: each kind with its values.</summary>
    public IEnumerable<KeyValuePair<string, string>> InheritedRows => Inherited.Except(Draft, IgnoreRule.ByKindAndValue).GroupBy(rule => rule.Kind)
        .Select(kind => new KeyValuePair<string, string>(ClientText.Get(kind.Key.ToString()), string.Join(", ", kind.Select(rule => rule.Value))));
    /// <summary>What stands in place of the inherited rules when none is left to show.</summary>
    public string InheritedEmpty => ClientText.Get(Inherited.Count == 0 ? ClientKey.EmptyIgnoreRules : ClientKey.AllListedAbove);
    /// <summary>The draft's rules, each with its bin.</summary>
    public IEnumerable<RuleRow> IgnoreRows => DraftRows(Draft, Inherited.ToHashSet(IgnoreRule.ByKindAndValue));
    private IEnumerable<RuleRow> DraftRows(IReadOnlyList<IgnoreRule> rules, HashSet<IgnoreRule> inherited) => rules.Select(rule =>
    {
        var kind = ClientText.Get(rule.Kind.ToString());
        var both = inherited.Contains(rule);
        return new RuleRow(rule.Value, both ? ClientText.Format(ClientKey.AlsoInSettings, kind) : kind,
            Command(() => Draft = Draft.Where(r => r != rule).ToArray()), Inherited: both);
    });
    /// <summary>The picked kind of the rule being typed; it stays for the next one and is no edit by itself.</summary>
    public IgnoreRule.KindName RuleKind { get => ruleKind; set { if (SetProperty(ref ruleKind, value)) OnPropertyChanged(nameof(RuleExample)); } }
    /// <summary>What a name of the picked kind looks like.</summary>
    public string RuleExample => PairDraft.RuleExample(RuleKind);
    private IgnoreRule Typed => new(RuleKind, RuleInput.Trim());
    /// <summary>The name being typed; Save includes it as a rule of the picked kind.</summary>
    public string RuleInput {get=>ruleInput;set{ if(SetProperty(ref ruleInput,value)) EditsChanged(); }}
    /// <summary>Editable ignore rules that have not necessarily been saved.</summary>
    public IReadOnlyList<IgnoreRule> Draft { get => draft; set { if(!draft.SequenceEqual(value) && SetProperty(ref draft,value)) { RowsChanged(); EditsChanged(); } } }
    // The rules as they were opened or last saved.
    private protected IReadOnlyList<IgnoreRule> Baseline { get; private set; } = [];
    private protected virtual void EditsChanged()
    {
        if (!ListEdited) ClearError();
        SaveList?.RaiseCanExecuteChanged();
        DiscardList?.RaiseCanExecuteChanged();
    }
    private void RowsChanged()
    {
        OnPropertyChanged(nameof(IgnoreRows));
        OnPropertyChanged(nameof(InheritedRows));
        OnPropertyChanged(nameof(InheritedEmpty));
    }
    internal void LoadRules(IEnumerable<IgnoreRule> rules) => Draft = Baseline = rules.ToArray();
    // The ignore rules a Save stores: the list plus the typed rule; a name the host would refuse throws for the Save boundary to report.
    private protected IgnoreRule[] StagedIgnores() => PairDraft.Ignores(Draft, string.IsNullOrWhiteSpace(RuleInput) ? [] : [Typed]);
    // Asks once about the opened rules that no longer apply after this Save. A refused name is told by the step that saves the rules.
    private protected bool ConfirmRemoval(string? name, ClientKey hint)
    {
        IgnoreRule[] rules;
        try { rules = StagedIgnores(); }
        catch (InvalidDataException) { return true; }
        var removed = PairDraft.Removed(Baseline, rules, Inherited);
        if (removed.Length == 0) return true;
        var lines = removed.Select(rule => ClientText.Format(ClientKey.HomeLine, ClientText.Get(rule.Kind.ToString()), rule.Value));
        return dialogs.Confirm(new(ClientText.Get(removed.Length == 1 ? ClientKey.RemoveIgnoreRule : ClientKey.RemoveIgnoreRules),
            string.Join(Environment.NewLine, [.. name == null ? lines : lines.Prepend(name), "", ClientText.Format(hint, Text.DesktopText.Device)]), ClientText.Get(ClientKey.SaveRules), ClientText.Get(ClientKey.Cancel), true));
    }
    /// <summary>Asks about unsaved edits of the rules for all pairs; false keeps them open, also while a Save is on its way.</summary>
    internal async Task<bool> ResolveList()
    {
        if (SaveList!.IsExecuting) return false;
        if (!ListEdited) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Cancel) return false;
        await (answer == DraftChoice.Save ? SaveList : DiscardList!).ExecuteAsync();
        return !ListEdited;
    }
    /// <summary>Saves the list of the pair <paramref name="name"/>, or the one for all pairs: <paramref name="send"/> sends the staged rules, or gives null when they are the opened ones, and <paramref name="saved"/> takes the saved list from the reply.</summary>
    internal async Task<bool> SaveRules(string? name, Func<bool> open, Func<IgnoreRule[], Task<ApiResult>?> send, Func<ApiResult, IEnumerable<IgnoreRule>?> saved)
    {
        if (!ListEdited) return true;
        var submitted=(Draft,RuleKind,RuleInput,Baseline);
        var rules = StagedIgnores();
        if (send(rules) is {} sent) {
            var reply=await sent;
            if (!open() || submitted!=(Draft,RuleKind,RuleInput,Baseline)) return false;
            ErrorMessage=reply.IsOk() ? null : HostOutcomeText.ForPair(name,reply);
            if(HostOutcomeText.TryAgain(reply,dialogs)) return await SaveRules(name,open,send,saved);
            if (!reply.IsOk() || saved(reply) is not {} list) return false;
            Baseline=list.ToArray();
        }
        Draft=Baseline; RuleInput=""; return true;
    }
}

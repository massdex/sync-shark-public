using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using Android.Widget;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The draft and controls for one editable list of ignore rules.</summary>
internal sealed class IgnoreEditor(ScreenActivity ui)
{
    internal string Input = "";
    private IgnoreRule.KindName ruleKind = PairDraft.RuleKinds[0].Key;
    internal IReadOnlyList<IgnoreRule> Draft = [], Baseline = [];
    internal EditText? Field;
    private LinearLayout? rules, inherited;
    private Task<IReadOnlyList<IgnoreRule>>? reading;
    internal bool Edited => PairDraft.HasEdits(0,Input,Draft,Baseline,null,null);
    private bool moving;
    private Action changed = null!;
    internal (IReadOnlyList<IgnoreRule>,IReadOnlyList<IgnoreRule>,IgnoreRule.KindName,string) Snapshot => (Baseline,Draft,ruleKind,Input);
    internal void Open(IReadOnlyList<IgnoreRule> opened,global::Android.OS.Bundle? state)
    {
        Baseline = opened; Draft = state?.GetString("ignoreRules") is {} edited ? System.Text.Json.JsonSerializer.Deserialize<IgnoreRule[]>(edited)! : Baseline;
        Input = state?.GetString("typedRule") ?? ""; ruleKind = (IgnoreRule.KindName)(state?.GetInt("ruleKind", (int)ruleKind) ?? (int)ruleKind);
    }
    internal void Store(global::Android.OS.Bundle state)
    {
        state.PutString("typedRule", Input); state.PutInt("ruleKind", (int)ruleKind);
        if (!Draft.SequenceEqual(Baseline)) state.PutString("ignoreRules", System.Text.Json.JsonSerializer.Serialize(Draft)); // A list that was not edited is read again.
    }
    internal void Discard() { Draft = Baseline; Input = ""; }
    // The list and the name that was typed and not added.
    internal IgnoreRule[] Staged() => PairDraft.Ignores(Draft,string.IsNullOrWhiteSpace(Input) ? [] : [TypedRule]);
    internal void Show(PairEditorView form,bool moving,Action changed,ClientKey labelKey)
    {
        this.moving = moving;
        this.changed = changed;
        // The kind stands above the name, which takes its label and its example from the kind.
        global::Android.Views.View kinds = null!; Google.Android.Material.TextField.TextInputLayout box = null!;
        kinds = SettingsCard.Row(form.Fields,"",null,GlyphPaths.Down,() => ChoiceMenu.Show(kinds,PairDraft.RuleKinds.Select(k => (k.Key,k.Value)).ToArray(),ruleKind,kind => { ruleKind = kind; ShowKind(); }));
        if (moving) { kinds.Enabled = false; kinds.Alpha = PairChoices.Unavailable; }
        Field = form.Field("",Input,true,!moving,s=>{ Input=s; changed(); });
        box = (Google.Android.Material.TextField.TextInputLayout)Field.Parent!.Parent!; ShowKind();
        void ShowKind() {
            var picked = ClientText.Get(ruleKind.ToString());
            SettingsCard.Say(kinds,ClientText.Get(ClientKey.RuleInputHint),picked,null);
            box.Hint = picked; box.PlaceholderText = PairDraft.RuleExample(ruleKind);
        }
        ui.Label(ClientText.Get(ClientKey.RulesHint),form.Fields).SetTextAppearance(Resource.Style.RowText);
        form.Button(ClientText.Get(ClientKey.Add),() => { if (AddRules(TypedRule)) Field.Text = ""; }).Enabled = !moving;
        rules = form.Card(ClientText.Get(labelKey));
        if (labelKey == ClientKey.PairRulesLabel) {
            inherited = form.Card(ClientText.Get(ClientKey.FromSettings));
            RefreshInherited();
        } else RuleRows();
        var common = form.Card(ClientText.Get(ClientKey.CommonRules));
        foreach (var (label,detail,values) in new (ClientKey,ClientKey?,ClientKey)[] { (ClientKey.TempRules,null,ClientKey.TempRuleValues), (ClientKey.WindowsRules,ClientKey.WindowsRulesDetail,ClientKey.WindowsRuleValues), (ClientKey.NodeRules,null,ClientKey.NodeRuleValues) })
            Row(common,ClientText.Get(label),detail is {} more ? ClientText.Get(more) : null,GlyphPaths.Add,ClientKey.Add,() => AddRules([.. IgnoreRule.Parse(ClientText.Get(values))]));
    }
    private void Row(LinearLayout card,string title,string? detail,string sign,ClientKey action,Action? tap = null)
    {
        var row = SettingsCard.Row(card,title,detail);
        if (moving) return;
        var button = PairEditorView.Sign(ui,ListRow.Trailing(row),sign,ClientText.Get(action),tap == null ? null : _=>tap());
        if (tap == null) { button.Enabled = false; button.Alpha = PairChoices.Unavailable; }
        button.ContentDescription = string.Join(ui.GetString(Resource.String.row_separator),ClientText.Get(action),title);
    }
    internal void RuleRows()
    {
        rules!.RemoveAllViews();
        var global = reading is { IsCompletedSuccessfully:true } ? reading.GetAwaiter().GetResult() : null;
        var both = global?.ToHashSet(IgnoreRule.ByKindAndValue);
        foreach (var rule in Draft) {
            var kind = ClientText.Get(rule.Kind.ToString());
            bool shared = both?.Contains(rule) == true;
            Row(rules,rule.Value,shared ? ClientText.Format(ClientKey.AlsoInSettings,kind) : kind,GlyphPaths.Close,shared ? ClientKey.RemoveFromPairOnly : ClientKey.Remove,
                () => { Draft = Draft.Where(r => r != rule).ToArray(); RuleRows(); changed(); });
        }
        // The rule that holds in every pair. It is only shown: it is not in the list of rules, so no Save stores it.
        Row(rules,IgnoreRule.Reserved.Value,global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason),GlyphPaths.Close,ClientKey.Remove);
        if (inherited == null || global == null) return;
        inherited.RemoveAllViews();
        foreach (var group in global.Except(Draft,IgnoreRule.ByKindAndValue).GroupBy(r=>r.Kind))
            SettingsCard.Row(inherited,ClientText.Get(group.Key.ToString()),string.Join(", ",group.Select(r=>r.Value)));
        if (inherited.ChildCount == 0) SettingsCard.Note(inherited,ClientText.Get(global.Count == 0 ? ClientKey.EmptyIgnoreRules : ClientKey.AllListedAbove));
        SettingsCard.Row(inherited,ClientText.Get(ClientKey.EditInSettings),null,GlyphPaths.Next,()=>IgnoreActivity.Open(ui));
    }
    internal static async Task<IReadOnlyList<IgnoreRule>> Read(ScreenActivity ui) =>
        (await Appearance.Saved())?.Ignores ?? throw new System.ComponentModel.WarningException(ui.GetString(Resource.String.host_unavailable));
    internal void RefreshInherited() => ui.Run(async () => {
        var current = reading = Read(ui);
        if (!current.IsCompletedSuccessfully) RuleRows();
        bool Here() => current == reading && Field != null && !ui.IsDestroyed && !ui.IsFinishing;
        inherited!.RemoveAllViews();
        inherited.AddView(InlineFolderLoad.Loading(ui));
        try { await current; if (Here()) RuleRows(); }
        catch (Exception e) when (InlineFolderLoad.Expected(e)) {
            if (!Here()) return;
            inherited.RemoveAllViews();
            inherited.AddView(InlineFolderLoad.Failed(ui,LogFiles.Report(nameof(Appearance.Saved),e),RefreshInherited));
        }
    });
    internal async Task<bool> Confirm(IgnoreRule[] staged,string? name = null)
    {
        if (Baseline.Count == 0) return true;
        var removed = PairDraft.Removed(Baseline,staged,name == null ? [] : await (Field == null ? Read(ui) : reading!));
        if (removed.Length == 0) return !ui.IsDestroyed && !ui.IsFinishing;
        var lines = removed.Select(rule => ClientText.Format(ClientKey.HomeLine,ClientText.Get(rule.Kind.ToString()),rule.Value));
        var hint = ClientText.Get(name == null ? ClientKey.RemoveGlobalRulesHint : ClientKey.RemovePairRulesHint);
        return await PairQuestions.Plain(ui,removed.Length == 1 ? ClientKey.RemoveIgnoreRule : ClientKey.RemoveIgnoreRules,
            string.Join(Environment.NewLine,[.. name == null ? lines : lines.Prepend(name), "",hint]),ClientKey.SaveRules) == PairQuestions.Accepted;
    }
    private IgnoreRule TypedRule => new(ruleKind,Input.Trim());
    // A refused name stays in its field with the reason.
    private bool AddRules(params IgnoreRule[] added)
    {
        try { Draft = PairDraft.Ignores(Draft,added); }
        catch (System.IO.InvalidDataException e) { if (Field != null) Field.Error = e.Message; else ui.Message(e.Message); return false; }
        RuleRows(); changed(); return true;
    }
}

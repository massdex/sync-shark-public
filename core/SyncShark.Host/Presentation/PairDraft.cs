using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The pair editor's draft rules every client follows: what a new pair starts with, when its account and Dropbox folder may change,
/// what a root move is, what must be filled in before Save, and which ignore-rule changes a Save sends.
/// </summary>
public static class PairDraft
{
    /// <summary>Whether the pair is a draft the host has not created yet; the host gives a pair its identity when it creates it.</summary>
    public static bool IsUnsaved(PairDef pair) => pair.Id.Length == 0;

    /// <summary>
    /// A new pair's draft, optionally copied from <paramref name="template"/>: the template's account when still connected, otherwise the
    /// first connected account; a template's Dropbox folder belongs to its account, so under another account it is chosen again.
    /// </summary>
    public static PairInfo New(PairDef? template, IReadOnlyDictionary<string, string> accounts)
    {
        var account = template != null && accounts.ContainsKey(template.ConnectionId) ? template.ConnectionId : accounts.Keys.FirstOrDefault() ?? "";
        return new(new("", template?.Name ?? ClientText.Get(ClientKey.NewPair), template?.LocalRoot ?? "", template?.ConnectionId == account ? template.RemoteRoot : "", "", account, new([], []), null, null), false, null, null, null);
    }

    /// <summary>Whether the draft holds edits other than a root move: staged folders, ignore rules, a typed rule or a new name.</summary>
    public static bool HasEdits(int stagedFolders, string typedRule, string ignores, string savedIgnores, string? name, string? savedName) =>
        stagedFolders != 0 || !string.IsNullOrWhiteSpace(typedRule) || ignores != savedIgnores || name != null && name != savedName;

    /// <summary>The account can change until the pair has ever completed its first sync, and not while a saved pair has other unsaved edits.</summary>
    public static bool AccountEditable(PairDef pair, bool edited) => IsUnsaved(pair) || !pair.Rules.FirstSynced && !edited;

    /// <summary>The account picker's tip: what it is, or why it is locked.</summary>
    public static string AccountTip(PairDef? pair, bool editable) =>
        ClientText.Get(editable ? ClientKey.Account : pair?.Rules.FirstSynced == true ? ClientKey.PairAccountLocked : ClientKey.SaveOrDiscardFirst);

    /// <summary>Connected accounts to choose from, plus the open pair's own account so it stays displayed, each with its label.</summary>
    public static IEnumerable<KeyValuePair<string, string>> AccountOptions(IEnumerable<string> ids, IReadOnlyDictionary<string, string> names, string? current) =>
        ids.Where(id => names.ContainsKey(id) || id == current).Select(id => new KeyValuePair<string, string>(id, AccountName.Label(names, id)));

    /// <summary>The draft under another account: its Dropbox folder is cleared, to be chosen again in that account.</summary>
    public static PairDef WithAccount(PairDef draft, string account) => draft with { ConnectionId = account, RemoteRoot = "" };

    /// <summary>The root move a saved pair's chosen account and Dropbox folder make, or null when they are the saved ones.</summary>
    public static PairDef? Move(PairDef saved, PairDef chosen) => chosen.ConnectionId == saved.ConnectionId && chosen.RemoteRoot == saved.RemoteRoot ? null : chosen;

    /// <summary>Whether two drafts list different folders: another local root, Dropbox folder or account.</summary>
    public static bool RootsChanged(PairDef before, PairDef after) =>
        before.LocalRoot != after.LocalRoot || before.RemoteRoot != after.RemoteRoot || before.ConnectionId != after.ConnectionId;

    /// <summary>Which root still needs a folder, as the text to show, or null; <paramref name="localName"/> names the client's own side.</summary>
    public static string? MissingFolder(PairDef draft, string localName) =>
        draft.LocalRoot.Length == 0 || draft.RemoteRoot.Length == 0 ? ClientText.Format(ClientKey.PairFolderMissing, draft.LocalRoot.Length == 0 ? localName : ClientText.Get(ClientKey.Dropbox)) : null;

    /// <summary>
    /// Why a new pair cannot be created, or null: a name, an existing local folder (the client's own check), a rooted Dropbox path and an
    /// account are all required. <paramref name="device"/> is the client's word for its own side.
    /// </summary>
    public static string? Invalid(PairDef draft, string name, Func<string, bool> localFolderExists, string device) =>
        string.IsNullOrWhiteSpace(name) || !localFolderExists(draft.LocalRoot) || !draft.RemoteRoot.StartsWith('/') || draft.ConnectionId.Length == 0
            ? ClientText.Format(ClientKey.InvalidPairFields, device) : null;

    /// <summary>The ignore rules a Save stores: the edited list plus the typed rule. Throws <see cref="InvalidDataException"/> when one does not parse.</summary>
    public static IgnoreRule[] Ignores(string ignores, string typedRule) =>
        IgnoreRule.Normalize(IgnoreRule.ParseForEdit(ignores).Concat(IgnoreRule.Parse(typedRule)).ToArray()).ToArray();

    /// <summary>
    /// The edited ignore rules, the saved ones, and the one-rule changes that turn the saved list into the edited one, removals first.
    /// Throws <see cref="InvalidDataException"/> when a rule does not parse.
    /// </summary>
    public static (IgnoreRule[] Rules, List<IgnoreRule> Saved, PairUpdate.RuleChange[] Changes) IgnoreChanges(string savedIgnores, string ignores)
    {
        var rules = IgnoreRule.Normalize(IgnoreRule.ParseForEdit(ignores)).ToArray();
        var before = IgnoreRule.Normalize(IgnoreRule.Parse(savedIgnores)).ToList();
        return (rules, before, before.Except(rules).Select(r => new PairUpdate.RuleChange(r, false)).Concat(rules.Except(before).Select(r => new PairUpdate.RuleChange(r, true))).ToArray());
    }

    /// <summary>The ignore rules as the editor's text.</summary>
    public static string IgnoreText(IEnumerable<IgnoreRule> rules) => string.Join(';', rules.Select(IgnoreRule.Format));

    /// <summary>
    /// Runs one Save: a new pair is created first; a root move is a Save on its own; then each other edit in order, stopping at the first
    /// that does not complete.
    /// </summary>
    public static async Task<bool> Save(bool unsaved, bool moving, Func<Task<bool>> create, Func<Task<bool>> move, params Func<Task<bool>>[] edits)
    {
        if (unsaved) { if (!await create()) return false; }
        else if (moving) return await move();
        foreach (var edit in edits) if (!await edit()) return false;
        return true;
    }
}

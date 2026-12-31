using SyncShark.Cli.Shared;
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
    /// It starts without rules of its own, even when the template has some.
    /// Without a template it is called New pair, or with the next free number when one of the pairs' <paramref name="names"/> is that.
    /// </summary>
    public static PairInfo New(PairDef? template, IReadOnlyDictionary<string, string> accounts, IEnumerable<string> names)
    {
        var taken = names.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var name = template?.Name ?? ClientText.Get(ClientKey.NewPair);
        for (var number = 2; template == null && taken.Contains(name); number++) name = ClientText.Format(ClientKey.NewPairNumbered, number);
        var account = template != null && accounts.ContainsKey(template.ConnectionId) ? template.ConnectionId : accounts.Keys.FirstOrDefault() ?? "";
        var kept = template?.ConnectionId == account ? template : null;
        return new(new("", name, template?.LocalRoot ?? "", kept?.RemoteRoot ?? "", kept?.Provider ?? "", account, new([], []), null, null) { RemoteRootId = kept?.RemoteRootId }, false, null, null, null);
    }

    /// <summary>Whether the draft holds edits other than a root move: staged folders, ignore rules, a typed rule or a new name.</summary>
    public static bool HasEdits(int stagedFolders, string typedRule, IReadOnlyList<IgnoreRule> ignores, IReadOnlyList<IgnoreRule> savedIgnores, string? name, string? savedName) =>
        stagedFolders != 0 || !string.IsNullOrWhiteSpace(typedRule) || !ignores.SequenceEqual(savedIgnores) || name != null && name != savedName;

    /// <summary>Endpoint edits do not mix with other unsaved changes on a saved pair.</summary>
    public static bool AccountEditable(PairDef pair,bool edited)=>IsUnsaved(pair) || !edited;

    /// <summary>The account picker's tip: what it is, or why it is locked.</summary>
    public static string AccountTip(PairDef? pair, bool editable) =>
        ClientText.Get(editable ? ClientKey.Account : ClientKey.SaveOrDiscardFirst);

    /// <summary>Connected accounts to choose from, plus the open pair's own account so it stays displayed, each with its label.</summary>
    public static IEnumerable<KeyValuePair<string, string>> AccountOptions(IEnumerable<string> ids, IReadOnlyDictionary<string, string> names, string? current) =>
        ids.Where(id => names.ContainsKey(id) || id == current).Select(id => new KeyValuePair<string, string>(id, AccountName.Label(names, id)));

    /// <summary>The draft under another account: its cloud folder is cleared, to be chosen again in that account. <paramref name="provider"/> is the account's service; without it the draft keeps its own.</summary>
    public static PairDef WithAccount(PairDef draft, string account, string? provider = null) =>
        draft with { ConnectionId = account, Provider = provider ?? draft.Provider, RemoteRoot = "", RemoteRootId = null };

    /// <summary>The draft with a chosen Google Drive folder, which is the root of the pair and known by its ID alone.</summary>
    public static PairDef WithDriveFolder(PairDef draft, string id) => draft with { RemoteRoot = "/", RemoteRootId = id };

    /// <summary>The root move a saved pair's chosen account and Dropbox folder make, or null when they are the saved ones.</summary>
    public static PairDef? Move(PairDef saved, PairDef chosen) => chosen.SameEndpoints(saved) ? null : chosen;

    /// <summary>Whether two drafts list different folders: another local root, Dropbox folder or account.</summary>
    public static bool RootsChanged(PairDef before, PairDef after) =>
        !before.SameEndpoints(after);

    /// <summary>Which root still needs a folder, as the text to show, or null; <paramref name="localName"/> names the client's own side.</summary>
    public static string? MissingFolder(PairDef draft, string localName) =>
        draft.LocalRoot.Length == 0 || draft.RemoteRoot.Length == 0 ? ClientText.Format(ClientKey.PairFolderMissing, draft.LocalRoot.Length == 0 ? localName :
            ClientText.Get(ClientText.Service(draft))) : null;

    /// <summary>
    /// Why a new pair cannot be created, or null: a name, an existing local folder (the client's own check), a rooted Dropbox path and an
    /// account are all required. <paramref name="device"/> is the client's word for its own side.
    /// </summary>
    public static string? Invalid(PairDef draft, string name, Func<string, bool> localFolderExists, string device) =>
        string.IsNullOrWhiteSpace(name) || !localFolderExists(draft.LocalRoot) || !draft.RemoteRoot.StartsWith('/') || draft.ConnectionId.Length == 0
            ? string.Format(ClientText.Get(ClientKey.InvalidPairFields, ClientText.Service(draft)), device) : null;

    /// <summary>The kinds a rule is picked from, each with its name, in the order they are offered; the first is picked at first.</summary>
    public static IReadOnlyList<KeyValuePair<IgnoreRule.KindName, string>> RuleKinds { get; } =
        new[] { IgnoreRule.KindName.FolderName, IgnoreRule.KindName.FileName, IgnoreRule.KindName.FileExtension, IgnoreRule.KindName.FileNamePrefix }
            .Select(kind => KeyValuePair.Create(kind, ClientText.Get(kind.ToString()))).ToArray();

    /// <summary>The example that stands in the empty name box for a kind.</summary>
    public static string RuleExample(IgnoreRule.KindName kind) => ClientText.Get(nameof(RuleExample) + kind);

    /// <summary>The list with more rules, each in its exact spelling; only the host stores a prepared value. A name the host would refuse is refused here with its sentence.</summary>
    public static IgnoreRule[] Ignores(IReadOnlyList<IgnoreRule> ignores, params IgnoreRule[] added) =>
        IgnoreRule.PrepareEdit(ignores, null, added, out _) is { } error ? throw new InvalidDataException(Text.Get(error)) : IgnoreRule.Ordered(ignores.Concat(added));

    /// <summary>Sends the opened list even when empty so an editor never requests a replacement.</summary>
    public static PairUpdate? IgnoreEdit(string id, IReadOnlyList<IgnoreRule> baseline, IgnoreRule[] rules) =>
        rules.SequenceEqual(baseline) ? null : new(id, rules, OriginalIgnores: baseline.ToArray());

    /// <summary>The opened rules that no longer apply once <paramref name="rules"/> are saved: no other rule in force covers them.</summary>
    public static IgnoreRule[] Removed(IReadOnlyList<IgnoreRule> baseline, IgnoreRule[] rules, IReadOnlyList<IgnoreRule> inherited) =>
        baseline.Except(new PairRules([], rules) { GlobalIgnores = inherited }.InForce(), IgnoreRule.ByKindAndValue).ToArray();

    /// <summary>
    /// Runs one Save: a new pair or root move is saved as one definition; then each other edit in order, stopping at the first
    /// that does not complete.
    /// </summary>
    public static async Task<bool> Save(bool unsaved, bool moving, Func<Task<bool>> create, Func<Task<bool>> move, params Func<Task<bool>>[] edits)
    {
        if (unsaved) return await create();
        else if (moving) return await move();
        foreach (var edit in edits) if (!await edit()) return false;
        return true;
    }
}

using System.Text.Json.Nodes;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Cases.Export;

/// <summary>Input→output vectors for the folder-state planner (one Save, no I/O).</summary>
internal static class FolderVectors
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(100);
    private static readonly DateTimeOffset Earlier = Now.AddDays(-1);

    public static JsonArray Build()
    {
        var vectors = new JsonArray();
        var settings = SettingsParser.Load();
        var synced = Pair();
        Plan(vectors, "S to N keeps clean baseline", synced, Root("A"), "A", FolderStateChange.NotSynced, caught: true);
        Plan(vectors, "S to N without proof", synced, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "S to D", synced, Root("A"), "A", FolderStateChange.DropboxOnly);
        Plan(vectors, "S to P", synced, Root("A"), "A", FolderStateChange.PcOnly);
        Plan(vectors, "S to D in sync", synced, Root("A"), "A", FolderStateChange.DropboxOnly, caught: true);
        Plan(vectors, "S to P in sync", synced, Root("A"), "A", FolderStateChange.PcOnly, caught: true);
        var waiting = synced with { Rules = synced.Rules with { Removals = [new("A", Side.Local)] } };
        Plan(vectors, "waiting to S", waiting, Root("A"), "A", FolderStateChange.Synced);
        Plan(vectors, "waiting to N", waiting, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "waiting refuses S inside", waiting, null, "A/Keep", FolderStateChange.Synced, children: ["Keep", "Other"]);
        Plan(vectors, "S to D nothing on pc", synced, Root("A", pc: false), "A", FolderStateChange.DropboxOnly);
        var notSynced = Pair(new Exclusion("A", Kept.Both, Earlier));
        foreach (var (word, b) in new[] { (FolderStateChange.Keep, OneSidePolicy.KeepEverything), (FolderStateChange.Respect, OneSidePolicy.RespectDeletes), (FolderStateChange.Match, OneSidePolicy.MatchExactly) })
            Plan(vectors, "N to S " + word, notSynced, Root("A"), "A", FolderStateChange.Synced, "pc", word);
        Plan(vectors, "Newest with Match refused", notSynced, null, "A", FolderStateChange.Synced, "newest", "match");
        var onlyDropbox = Pair(new Exclusion("A", Kept.Remote));
        Plan(vectors, "D to S", onlyDropbox, Root("A", pc: false), "A", FolderStateChange.Synced, "pc", "match");
        Plan(vectors, "P to S", Pair(new Exclusion("A", Kept.Local)), Root("A", dropbox: false), "A", FolderStateChange.Synced);
        Plan(vectors, "D to P refused", onlyDropbox, Root("A", pc: false), "A", FolderStateChange.PcOnly);
        Plan(vectors, "D star report", onlyDropbox, Root("A"), "A", null);
        Plan(vectors, "D star to N", onlyDropbox, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "D star to S", onlyDropbox, Root("A"), "A", FolderStateChange.Synced);
        Plan(vectors, "D star to P", onlyDropbox, Root("A"), "A", FolderStateChange.PcOnly);
        Plan(vectors, "D star to D", onlyDropbox, Root("A"), "A", FolderStateChange.DropboxOnly);
        Plan(vectors, "D star file root", onlyDropbox, Root("A") with { Local = new LocalFacts(false, 7, 5, 99) }, "A", FolderStateChange.DropboxOnly);
        var pending = Pair(new Exclusion("A", Kept.Remote)) with { Rules = new([new("A", Kept.Remote)], [], Removals: [new("A", Side.Local, "42")]) };
        Plan(vectors, "pending refuses N", pending, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "pending refuses S", pending, Root("A", dropbox: false), "A", FolderStateChange.Synced);
        Plan(vectors, "pending refuses S inside", pending, null, "A/Keep", FolderStateChange.Synced, children: ["Keep", "Other"]);
        Plan(vectors, "pending report inside", pending, null, "A/Keep", null);
        var nested = Pair(new Exclusion("A/B", Kept.Both, Earlier));
        Plan(vectors, "replace nested", nested, Root("A"), "A", FolderStateChange.DropboxOnly);
        Plan(vectors, "N leaves nested", nested, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "partial selection", notSynced, null, "A/Keep", FolderStateChange.Synced, children: ["Keep", "Other", "file.txt"]);
        Plan(vectors, "nested own state", notSynced, null, "A/Inner", FolderStateChange.NotSynced);
        Plan(vectors, "pair root refused", synced, null, "", FolderStateChange.NotSynced);
        Plan(vectors, "another folder's row", synced, Root("B"), "A", FolderStateChange.DropboxOnly);
        Plan(vectors, "path with a backslash", synced, null, @"A\B", FolderStateChange.NotSynced, caught: true);
        var overlapping = Pair(new Exclusion("A/B", Kept.Both), new Exclusion("A", Kept.Local));
        Plan(vectors, "report under two nested rules", overlapping, null, "A/B/C", null);
        Plan(vectors, "report at the inner of two rules", overlapping, null, "A/B", null);
        foreach (var (differs, oneSide) in new (string?, string?)[] { (null, null), ("newest", "match"), ("pc", null), ("dropbox", "keep"), ("bogus", null), (null, "bogus") })
        {
            var args = new JsonObject { ["differs"] = Json.Text(differs), ["one_side"] = Json.Text(oneSide) };
            vectors.Add(Json.Outcome(new() { ["call"] = Json.Text("Choices"), ["args"] = args }, () =>
            {
                var (a, b) = FolderStatePlan.Choices(differs, oneSide, settings);
                return new JsonObject { ["differs"] = Json.Text(a.ToString()), ["one_side"] = Json.Text(b.ToString()) };
            }));
        }
        return vectors;
    }

    private static void Plan(JsonArray vectors, string id, PairDef pair, ItemRow? root, string path, string? state,
        string? differs = null, string? oneSide = null, bool caught = false, IReadOnlyList<string>? children = null)
    {
        var settings = SettingsParser.Load();
        vectors.Add(Json.Outcome(new()
        {
            ["id"] = Json.Text(id),
            ["input"] = new JsonObject
            {
                ["pair"] = ContractJson.Pair(pair),
                ["root"] = root is null ? null : ContractJson.Row(root),
                ["path"] = Json.Text(path),
                ["state"] = Json.Text(state),
                ["differs"] = Json.Text(differs),
                ["one_side"] = Json.Text(oneSide),
                ["caught_up"] = JsonValue.Create(caught),
                ["children"] = Json.Strings(children),
                // The planner's clock: expected Since values are computed from this exact instant.
                ["now"] = Json.Time(Now),
            },
        }, () =>
        {
            var (rules, effects, rows) = FolderStatePlan.Evaluate([new(path, state, differs, oneSide)],
                settings, pair, root is null ? [] : [root], Now, caught, _ => children ?? []);
            return new JsonObject
            {
                ["rules"] = ContractJson.Rules(rules),
                ["effects"] = Json.Array(effects.Select(e => new JsonObject { ["key"] = Json.Text(e.Key), ["clear"] = Json.Text(e.Clear.ToString()), ["mark_due"] = JsonValue.Create(e.MarkDue) })),
                ["rows"] = Json.Array(rows.Select(o => new JsonObject
                {
                    ["path"] = Json.Text(o.Path), ["stored"] = Json.Text(o.Stored), ["displayed"] = Json.Text(o.Displayed), ["appeared"] = JsonValue.Create(o.Appeared),
                    ["state"] = Json.Text(o.State), ["outcome"] = Json.Text(o.Outcome), ["counts"] = Json.Text(o.Counts),
                    ["reachable"] = Json.Strings(o.Reachable), ["replaced"] = Json.Strings(o.Replaced),
                })),
            };
        }));
    }

    private static PairDef Pair(params Exclusion[] rules) => new("p", "Pair A", @"C:\Pair", "/Pair", "dropbox", "account", new(rules, []), null, null);

    private static ItemRow Root(string path, bool pc = true, bool dropbox = true) => new(PathNames.Key(path), path, pc ? "x" : null, dropbox ? "x" : null,
        pc ? new LocalFacts(true, 42, 0, 0) : null, dropbox ? new RemoteFacts(true, "id:dbx", null, null, 0, 0) : null, null, 0, null);
}

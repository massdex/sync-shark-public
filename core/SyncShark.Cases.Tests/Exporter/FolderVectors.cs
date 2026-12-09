using System.Text.Json.Nodes;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Input→output vectors for the folder-state planner (one Save, no I/O).</summary>
internal static class FolderVectors
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(100);
    private static readonly DateTimeOffset Earlier = Now.AddDays(-1);

    public static JsonArray Build()
    {
        var vectors = new JsonArray();
        var synced = Pair();
        Plan(vectors, "S to N keeps clean baseline", synced, Root("A"), "A", FolderStateChange.NotSynced, caught: true);
        Plan(vectors, "S to N without proof", synced, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "S to D", synced, Root("A"), "A", FolderStateChange.DropboxOnly);
        Plan(vectors, "S to P", synced, Root("A"), "A", FolderStateChange.PcOnly);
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
        Plan(vectors, "pending to N", pending, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "pending to S", pending, Root("A", dropbox: false), "A", FolderStateChange.Synced);
        var nested = Pair(new Exclusion("A/B", Kept.Both, Earlier));
        Plan(vectors, "replace nested", nested, Root("A"), "A", FolderStateChange.DropboxOnly);
        Plan(vectors, "N leaves nested", nested, Root("A"), "A", FolderStateChange.NotSynced);
        Plan(vectors, "partial selection", notSynced, null, "A/Keep", FolderStateChange.Synced, children: ["Keep", "Other", "file.txt"]);
        Plan(vectors, "nested own state", notSynced, null, "A/Inner", FolderStateChange.NotSynced);
        Plan(vectors, "pair root refused", synced, null, "", FolderStateChange.NotSynced);
        foreach (var (differs, oneSide) in new (string?, string?)[] { (null, null), ("newest", "match"), ("pc", null), ("dropbox", "keep"), ("bogus", null), (null, "bogus") })
        {
            var vector = new JsonObject { ["call"] = Json.Text("Choices"), ["args"] = new JsonObject { ["differs"] = Json.Text(differs), ["one_side"] = Json.Text(oneSide) } };
            try
            {
                var (a, b) = FolderStatePlan.Choices(differs, oneSide, SettingsParser.Load());
                vector["result"] = new JsonObject { ["differs"] = Json.Text(a.ToString()), ["one_side"] = Json.Text(b.ToString()) };
            }
            catch (Exception error) { vector["throws"] = Json.Text(error.GetType().Name); }
            vectors.Add(vector);
        }
        return vectors;
    }

    private static void Plan(JsonArray vectors, string id, PairDef pair, ItemRow? root, string path, string? state,
        string? differs = null, string? oneSide = null, bool caught = false, IReadOnlyList<string>? children = null)
    {
        var vector = new JsonObject
        {
            ["id"] = Json.Text(id),
            ["input"] = new JsonObject
            {
                ["pair"] = PairJson(pair),
                ["root"] = root is null ? null : RootJson(root),
                ["path"] = Json.Text(path),
                ["state"] = Json.Text(state),
                ["differs"] = Json.Text(differs),
                ["one_side"] = Json.Text(oneSide),
                ["caught_up"] = JsonValue.Create(caught),
                ["children"] = Json.Strings(children),
            },
        };
        try
        {
            var row = FolderStatePlan.Parse(new FolderStateChange(path, state, differs, oneSide), SettingsParser.Load());
            var facts = new FolderStatePlan.Facts(caught ? new HashSet<string>([PathNames.Key(path)]) : new HashSet<string>(), _ => children ?? []);
            var (rules, effects, rows) = new FolderStatePlan(pair, k => root?.Key == k ? root : null, Now).Apply([row], facts);
            vector["result"] = new JsonObject
            {
                ["rules"] = RulesJson(rules),
                ["effects"] = Pairs(effects.Select(e => new JsonObject { ["key"] = Json.Text(e.Key), ["clear"] = Json.Text(e.Clear.ToString()), ["mark_due"] = JsonValue.Create(e.MarkDue) })),
                ["rows"] = Pairs(rows.Select(o => new JsonObject
                {
                    ["path"] = Json.Text(o.Path), ["stored"] = Json.Text(o.Stored), ["displayed"] = Json.Text(o.Displayed), ["appeared"] = JsonValue.Create(o.Appeared),
                    ["state"] = Json.Text(o.State), ["outcome"] = Json.Text(o.Outcome), ["counts"] = Json.Text(o.Counts),
                    ["reachable"] = Json.Strings(o.Reachable), ["replaced"] = Json.Strings(o.Replaced),
                })),
            };
        }
        catch (Exception error) { vector["throws"] = Json.Text(error.GetType().Name); }
        vectors.Add(vector);
    }

    private static JsonObject RulesJson(PairRules rules) => new()
    {
        ["exclusions"] = Pairs(rules.Exclusions.Select(e => new JsonObject { ["path"] = Json.Text(e.Path), ["kept"] = Json.Text(e.Kept.ToString()), ["since"] = Json.Time(e.Since) })),
        ["first_syncs"] = Pairs(rules.FirstSyncs.Select(r => new JsonObject { ["path"] = Json.Text(r.Path), ["differs"] = Json.Text(r.Differs.ToString()), ["one_side"] = Json.Text(r.OneSide.ToString()), ["since"] = Json.Time(r.Since) })),
        ["removals"] = Pairs(rules.Removals.Select(r => new JsonObject { ["path"] = Json.Text(r.Path), ["side"] = Json.Text(r.Side.ToString()), ["root_id"] = Json.Text(r.RootId), ["version"] = Json.Text(r.Version) })),
    };

    private static PairDef Pair(params Exclusion[] rules) => new("p", "Pair A", @"C:\Pair", "/Pair", "dropbox", "account", new(rules, []), null, null);

    private static ItemRow Root(string path, bool pc = true, bool dropbox = true) => new(PathNames.Key(path), path, pc ? "x" : null, dropbox ? "x" : null,
        pc ? new LocalFacts(true, 42, 0, 0) : null, dropbox ? new RemoteFacts(true, "id:dbx", null, null, 0, 0) : null, null, 0, null);

    private static JsonObject PairJson(PairDef pair) => new()
    {
        ["id"] = Json.Text(pair.Id), ["name"] = Json.Text(pair.Name), ["local_root"] = Json.Text(pair.LocalRoot), ["remote_root"] = Json.Text(pair.RemoteRoot),
        ["exclusions"] = Pairs(pair.Rules.Exclusions.Select(e => new JsonObject { ["path"] = Json.Text(e.Path), ["kept"] = Json.Text(e.Kept.ToString()), ["since"] = Json.Time(e.Since) })),
        ["removals"] = Pairs(pair.Rules.Removals.Select(r => new JsonObject { ["path"] = Json.Text(r.Path), ["side"] = Json.Text(r.Side.ToString()), ["root_id"] = Json.Text(r.RootId), ["version"] = Json.Text(r.Version) })),
    };

    private static JsonObject RootJson(ItemRow root) => new()
    {
        ["path"] = Json.Text(root.Path), ["local"] = root.Local is null ? null : JsonValue.Create(root.Local.IsFolder),
        ["remote"] = root.Remote is null ? null : Json.Text(root.Remote.Id),
    };

    private static JsonArray Pairs<T>(IEnumerable<T> items) where T : JsonNode
    {
        var array = new JsonArray();
        foreach (var item in items) array.Add(item);
        return array;
    }
}

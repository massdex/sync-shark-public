using System.Text.Json.Nodes;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Turns one case row (expanded from its random family) into the shared JSON the ArkTS runner reads.</summary>
internal static class CaseExport
{
    public static JsonObject Row(CaseRow row, string? family, int? seed, string? templateId) => new()
    {
        ["id"] = Json.Text(row.Id),
        ["template_id"] = Json.Text(templateId),
        ["world"] = Json.Text(row.World.ToString()),
        ["setup"] = Start(row.Setup),
        ["steps"] = Json.Array(row.Steps.Select(Step)),
        ["expected"] = Json.Array(row.Expected.Select(ExpectedPairJson)),
        ["dropped_reason"] = Json.Text(row.DroppedReason),
        ["removable_volume_only"] = JsonValue.Create(row.RemovableVolumeOnly),
        ["turn_size"] = row.TurnSize is { } turn ? Json.Ticks(turn) : null,
        ["check_notices"] = JsonValue.Create(row.CheckNotices),
        ["children_first_tombstones"] = JsonValue.Create(row.ChildrenFirstTombstones),
        ["continuation_latency"] = row.ContinuationLatency == default ? null : Json.Span(row.ContinuationLatency),
        ["random_family"] = Json.Text(family),
        ["seed"] = seed is { } value ? Json.Ticks(value) : null,
        ["windows_only_tags"] = Json.Strings(WindowsOnlyTags(row)),
    };

    private static JsonObject Start(StartState start) => new()
    {
        ["pc_tree"] = Tree(start.PcTree),
        ["pairs"] = Json.Array(start.Pairs.Select(PairStartJson)),
    };

    private static JsonObject PairStartJson(PairStart pair) => new()
    {
        ["pair"] = Json.Text(pair.Pair),
        ["remote_tree"] = Tree(pair.RemoteTree),
        // null means settle the setup (see CaseRow.cs); an empty array means no base rows were seeded.
        ["base_rows"] = ContractJson.Keyed(pair.BaseRows, ContractJson.Facts),
        ["deletions"] = ContractJson.Keyed(pair.Deletions, ContractJson.Deletion),
        ["policy"] = Json.Text(pair.Policy.ToString()),
        ["first_sync_done"] = JsonValue.Create(pair.FirstSyncDone),
        ["rules"] = ContractJson.RulesOrNull(pair.Rules),
        ["clock"] = ContractJson.Clock(pair.Clock),
    };

    private static JsonArray Tree(IReadOnlyList<TreeEntry> tree) => Json.Array(tree.Select(Entry));

    private static JsonObject Entry(TreeEntry entry) => new()
    {
        ["path"] = Json.Text(entry.Path),
        ["kind"] = Json.Text(entry.Bytes is null ? "folder" : "file"),
        ["bytes"] = Json.Bytes(entry.Bytes),
        ["modified"] = Json.Time(entry.Modified),
        ["access"] = Json.Text(entry.Access.ToString()),
        ["link_target"] = Json.Text(entry.LinkTarget),
    };

    private static JsonObject Step(CaseStep step) => step switch
    {
        Stimulus stimulus => StimulusJson(stimulus),
        CreateJunction junction => new JsonObject { ["kind"] = Json.Text("create_junction"), ["pair"] = Json.Text(junction.Pair), ["path"] = Json.Text(junction.Path), ["target"] = Json.Text(junction.Target), ["settle"] = JsonValue.Create(junction.Settle) },
        InjectFault inject => new JsonObject { ["kind"] = Json.Text("inject_fault"), ["pair"] = Json.Text(inject.Pair), ["fault"] = FaultJson(inject.Fault), ["settle"] = JsonValue.Create(inject.Settle), ["on_fire"] = inject.OnFire is { } fire ? StimulusJson(fire) : null },
        DuringDownload during => new JsonObject { ["kind"] = Json.Text("during_download"), ["stimulus"] = StimulusJson(during.Edit) },
        KillAfterRecycle kill => new JsonObject { ["kind"] = Json.Text("kill_after_recycle"), ["pair"] = Json.Text(kill.Pair), ["path"] = Json.Text(kill.Path), ["settle"] = JsonValue.Create(false) },
        BeforeRemoteMove before => new JsonObject { ["kind"] = Json.Text("before_remote_move"), ["pair"] = Json.Text(before.Pair), ["child"] = Json.Text(before.Child) },
        Restart restart => new JsonObject { ["kind"] = Json.Text("restart"), ["pair"] = Json.Text(restart.Pair), ["restart"] = Json.Text(restart.Kind.ToString()), ["at_member"] = restart.AtMember is { } fault ? FaultJson(fault) : null, ["settle"] = JsonValue.Create(restart.Settle) },
        TrimBin trim => new JsonObject { ["kind"] = Json.Text("trim_bin"), ["pair"] = Json.Text(trim.Pair), ["entries"] = Json.Array(trim.Entries.Select(bin => new JsonObject { ["entry"] = Entry(bin.Entry), ["creation_offset_from_cutoff"] = Json.Span(bin.CreationOffsetFromCutoff) })), ["expected_survivors"] = Json.Strings(trim.ExpectedSurvivors), ["settle"] = JsonValue.Create(trim.Settle) },
        AddPair add => new JsonObject { ["kind"] = Json.Text("add_pair"), ["pair"] = Json.Text(add.Pair), ["configuration"] = PairStartJson(add.Configuration), ["settle"] = JsonValue.Create(add.Settle) },
        RemovePair remove => new JsonObject { ["kind"] = Json.Text("remove_pair"), ["pair"] = Json.Text(remove.Pair), ["settle"] = JsonValue.Create(remove.Settle) },
        _ => throw new NotSupportedException($"Unknown case step {step.GetType().FullName} (pair {step.Pair}); add its serializer to CaseExport.Step."),
    };

    private static JsonObject StimulusJson(Stimulus stimulus) => new()
    {
        ["kind"] = Json.Text("stimulus"),
        ["pair"] = Json.Text(stimulus.Pair),
        ["side"] = Json.Text(stimulus.Side.ToString()),
        ["operation"] = Json.Text(stimulus.Operation.ToString()),
        ["path"] = Json.Text(stimulus.Path),
        ["target"] = Json.Text(stimulus.Target),
        ["bytes"] = Json.Bytes(stimulus.Bytes),
        ["modified"] = Json.Time(stimulus.Modified),
        ["settle"] = JsonValue.Create(stimulus.Settle),
    };

    private static JsonObject FaultJson(Fault fault) => new()
    {
        ["call"] = Json.Text(fault.Call), ["member"] = Json.Ticks(fault.Member), ["occurrence"] = Json.Ticks(fault.Occurrence), ["kind"] = Json.Text(fault.Kind.ToString()),
    };

    private static JsonObject ExpectedPairJson(ExpectedPair pair) => new()
    {
        ["pair"] = Json.Text(pair.Pair),
        ["state"] = Json.Text(pair.State.ToString()),
        ["pc_tree"] = Tree(pair.PcTree),
        ["remote_tree"] = Tree(pair.RemoteTree),
        ["effects"] = Json.Array(pair.Effects.Select(e => new JsonObject { ["side"] = Json.Text(e.Side.ToString()), ["op"] = Json.Text(e.Operation.ToString()), ["path"] = Json.Text(e.Path), ["target"] = Json.Text(e.Target) })),
        ["notices"] = Json.Array(pair.Notices.Select(n => new JsonObject { ["path"] = Json.Text(n.Path), ["cause"] = Json.Text(n.Cause.ToString()) })),
        ["repair_only"] = Json.Strings(pair.RepairOnly),
        ["pair_error"] = Json.Text(pair.PairError?.ToString()),
        ["same_stamp"] = Json.Strings(pair.SameStamp),
        ["based_without_need_hash"] = Json.Strings(pair.BasedWithoutNeedHash),
    };

    // Rows that cannot run on a non-Windows host carry the reason.
    private static List<string> WindowsOnlyTags(CaseRow row)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        if (row.Random?.Family == RandomFamily.OnlineOnly) tags.Add("online_only");
        if (row.RemovableVolumeOnly) tags.Add("removable_volume");
        foreach (var entry in row.Setup.PcTree.Concat(row.Setup.Pairs.SelectMany(p => p.RemoteTree)).Concat(row.Expected.SelectMany(e => e.PcTree.Concat(e.RemoteTree))))
            Tag(entry.Access, tags);
        void StepsOf(IReadOnlyList<CaseStep> steps)
        {
            foreach (var step in steps)
                switch (step)
                {
                    case Stimulus s: Op(s, tags);
                        break;
                    case DuringDownload d: Op(d.Edit, tags);
                        break;
                    case InjectFault i: if (i.OnFire is { } f) Op(f, tags);
                        break;
                    case TrimBin t: foreach (var bin in t.Entries) Tag(bin.Entry.Access, tags);
                        break;
                    case AddPair a:
                        foreach (var entry in a.Configuration.RemoteTree) Tag(entry.Access, tags);
                        break;
                }
        }
        StepsOf(row.Steps);
        return [.. tags.OrderBy(t => t, StringComparer.Ordinal)];
    }

    private static void Op(Stimulus stimulus, HashSet<string> tags)
    {
        switch (stimulus.Operation)
        {
            case StimulusKind.OpenFile or StimulusKind.FreeSpace or StimulusKind.KeepOnPc or StimulusKind.Reset or StimulusKind.RegistrationLoss:
                tags.Add("online_only"); break;
            case StimulusKind.HardLink: tags.Add("hard_link"); break;
            case StimulusKind.CreateReparseLink: tags.Add("reparse_point"); break;
            case StimulusKind.CreatePlaceholder: tags.Add("placeholder"); break;
        }
    }

    private static void Tag(EntryAccess access, HashSet<string> tags)
    {
        if (access == EntryAccess.ReparseLink) tags.Add("reparse_point");
        if (access == EntryAccess.Placeholder) tags.Add("placeholder");
        if (access == EntryAccess.Unreadable) tags.Add("unreadable");
    }
}

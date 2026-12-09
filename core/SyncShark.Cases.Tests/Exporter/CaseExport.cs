using System.Text.Json.Nodes;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Turns one case row (expanded from its random family) into the shared JSON the ArkTS runner reads.</summary>
internal static class CaseExport
{
    public static JsonObject Row(CaseRow row, string? family, int? seed, string? templateId)
    {
        var node = new JsonObject
        {
            ["id"] = Json.Text(row.Id),
            ["template_id"] = Json.Text(templateId),
            ["world"] = Json.Text(row.World.ToString()),
            ["setup"] = Start(row.Setup),
            ["steps"] = Steps(row.Steps),
            ["expected"] = Expected(row.Expected),
            ["dropped_reason"] = Json.Text(row.DroppedReason),
            ["removable_volume_only"] = Json.Flag(row.RemovableVolumeOnly),
            ["turn_size"] = row.TurnSize is { } turn ? Json.Ticks(turn) : null,
            ["check_notices"] = JsonValue.Create(row.CheckNotices),
            ["children_first_tombstones"] = Json.Flag(row.ChildrenFirstTombstones),
            ["continuation_latency"] = row.ContinuationLatency == default ? null : Json.Span(row.ContinuationLatency),
            ["random_family"] = Json.Text(family),
            ["seed"] = seed is { } value ? Json.Ticks(value) : null,
            ["windows_only_tags"] = Json.Strings(WindowsOnlyTags(row)),
        };
        if (family is not null) node["windows_only"] = Json.Flag(WindowsOnlyTags(row).Count > 0);
        return node;
    }

    private static JsonObject Start(StartState start) => new()
    {
        ["pc_tree"] = Tree(start.PcTree),
        ["pairs"] = Pairs(start.Pairs.Select(PairStartJson)),
    };

    private static JsonObject PairStartJson(PairStart pair) => new()
    {
        ["pair"] = Json.Text(pair.Pair),
        ["remote_tree"] = Tree(pair.RemoteTree),
        ["base_rows"] = Keyed(pair.BaseRows, Facts),
        ["deletions"] = Keyed(pair.Deletions, Deletion),
        ["policy"] = Json.Text(pair.Policy.ToString()),
        ["first_sync_done"] = Json.Flag(pair.FirstSyncDone),
        ["rules"] = Rules(pair.Rules),
        ["clock"] = pair.Clock is { } clock ? new JsonObject { ["offset"] = Json.Span(clock.Offset), ["uncertainty"] = Json.Span(clock.Uncertainty) } : null,
    };

    private static JsonObject? Rules(PairRules? rules) => rules is null ? null : new JsonObject
    {
        ["exclusions"] = Pairs(rules.Exclusions.Select(e => new JsonObject
        {
            ["path"] = Json.Text(e.Path), ["kept"] = Json.Text(e.Kept.ToString()), ["since"] = Json.Time(e.Since),
        })),
        ["ignores"] = Pairs(rules.Ignores.Select(r => new JsonObject { ["kind"] = Json.Text(r.Kind.ToString()), ["value"] = Json.Text(r.Value) })),
        ["new_files_online_only"] = Json.Flag(rules.NewFilesOnlineOnly),
        ["dropbox_icon"] = Json.Flag(rules.DropboxIcon),
        ["paused"] = Json.Flag(rules.Paused),
        ["resume_at"] = Json.Time(rules.ResumeAt),
        ["first_syncs"] = Pairs(rules.FirstSyncs.Select(r => new JsonObject
        {
            ["path"] = Json.Text(r.Path), ["differs"] = Json.Text(r.Differs.ToString()), ["one_side"] = Json.Text(r.OneSide.ToString()),
            ["since"] = Json.Time(r.Since), ["scanned"] = Json.Flag(r.Scanned),
        })),
        ["removals"] = Pairs(rules.Removals.Select(r => new JsonObject
        {
            ["path"] = Json.Text(r.Path), ["side"] = Json.Text(r.Side.ToString()), ["root_id"] = Json.Text(r.RootId), ["version"] = Json.Text(r.Version),
        })),
        ["first_synced"] = Json.Flag(rules.FirstSynced),
        ["fix_windows_names"] = rules.FixWindowsNames is { } fix ? Json.Flag(fix) : null,
    };

    private static JsonObject Facts(BaseFacts facts) => new()
    {
        ["is_folder"] = JsonValue.Create(facts.IsFolder),
        ["local_file_id"] = Json.Ticks(facts.LocalFileId),
        ["local_size"] = Json.Ticks(facts.LocalSize),
        ["local_mtime_ticks"] = Json.Ticks(facts.LocalMtimeTicks),
        ["remote_id"] = Json.Text(facts.RemoteId),
        ["remote_rev"] = Json.Text(facts.RemoteRev),
        ["remote_hash"] = Json.Text(facts.RemoteHash),
        ["remote_size"] = Json.Ticks(facts.RemoteSize),
        ["remote_modified"] = Json.Ticks(facts.RemoteModified),
    };

    private static JsonObject Deletion(DeletionRecord deletion) => new()
    {
        ["is_deleted"] = JsonValue.Create(deletion.IsDeleted),
        ["deleted_at"] = Json.Time(deletion.DeletedAt),
        ["last_hash"] = Json.Text(deletion.LastHash),
    };

    private static JsonArray Tree(IReadOnlyList<TreeEntry> tree) => Pairs(tree.Select(Entry));

    private static JsonObject Entry(TreeEntry entry) => new()
    {
        ["path"] = Json.Text(entry.Path),
        ["kind"] = Json.Text(entry.Bytes is null ? "folder" : "file"),
        ["bytes"] = Json.Bytes(entry.Bytes),
        ["modified"] = Json.Time(entry.Modified),
        ["access"] = Json.Text(entry.Access.ToString()),
        ["link_target"] = Json.Text(entry.LinkTarget),
    };

    private static JsonArray Steps(IReadOnlyList<CaseStep> steps) => Pairs(steps.Select(Step));

    private static JsonObject Step(CaseStep step) => step switch
    {
        Stimulus stimulus => StimulusJson(stimulus),
        CreateJunction junction => new JsonObject { ["kind"] = Json.Text("create_junction"), ["pair"] = Json.Text(junction.Pair), ["path"] = Json.Text(junction.Path), ["target"] = Json.Text(junction.Target), ["settle"] = JsonValue.Create(junction.Settle) },
        InjectFault inject => new JsonObject { ["kind"] = Json.Text("inject_fault"), ["pair"] = Json.Text(inject.Pair), ["fault"] = FaultJson(inject.Fault), ["settle"] = JsonValue.Create(inject.Settle), ["on_fire"] = inject.OnFire is { } fire ? StimulusJson(fire) : null },
        DuringDownload during => new JsonObject { ["kind"] = Json.Text("during_download"), ["stimulus"] = StimulusJson(during.Edit) },
        BeforeRemoteMove before => new JsonObject { ["kind"] = Json.Text("before_remote_move"), ["pair"] = Json.Text(before.Pair), ["child"] = Json.Text(before.Child) },
        Restart restart => new JsonObject { ["kind"] = Json.Text("restart"), ["pair"] = Json.Text(restart.Pair), ["restart"] = Json.Text(restart.Kind.ToString()), ["at_member"] = restart.AtMember is { } fault ? FaultJson(fault) : null, ["settle"] = JsonValue.Create(restart.Settle) },
        TrimBin trim => new JsonObject { ["kind"] = Json.Text("trim_bin"), ["pair"] = Json.Text(trim.Pair), ["entries"] = Pairs(trim.Entries.Select(bin => new JsonObject { ["entry"] = Entry(bin.Entry), ["creation_offset_from_cutoff"] = Json.Span(bin.CreationOffsetFromCutoff) })), ["expected_survivors"] = Json.Strings(trim.ExpectedSurvivors), ["settle"] = JsonValue.Create(trim.Settle) },
        AddPair add => new JsonObject { ["kind"] = Json.Text("add_pair"), ["pair"] = Json.Text(add.Pair), ["configuration"] = PairStartJson(add.Configuration), ["settle"] = JsonValue.Create(add.Settle) },
        RemovePair remove => new JsonObject { ["kind"] = Json.Text("remove_pair"), ["pair"] = Json.Text(remove.Pair), ["settle"] = JsonValue.Create(remove.Settle) },
        _ => throw new InvalidDataException(step.GetType().Name),
    };

    private static JsonObject StimulusJson(Stimulus s) => new()
    {
        ["kind"] = Json.Text("stimulus"),
        ["pair"] = Json.Text(s.Pair),
        ["side"] = Json.Text(s.Side.ToString()),
        ["operation"] = Json.Text(s.Operation.ToString()),
        ["path"] = Json.Text(s.Path),
        ["target"] = Json.Text(s.Target),
        ["bytes"] = Json.Bytes(s.Bytes),
        ["modified"] = Json.Time(s.Modified),
        ["settle"] = JsonValue.Create(s.Settle),
    };

    private static JsonObject FaultJson(Fault fault) => new()
    {
        ["call"] = Json.Text(fault.Call), ["member"] = Json.Ticks(fault.Member), ["occurrence"] = Json.Ticks(fault.Occurrence), ["kind"] = Json.Text(fault.Kind.ToString()),
    };

    private static JsonArray Expected(IReadOnlyList<ExpectedPair> expected) => Pairs(expected.Select(pair => new JsonObject
    {
        ["pair"] = Json.Text(pair.Pair),
        ["state"] = Json.Text(pair.State.ToString()),
        ["pc_tree"] = Tree(pair.PcTree),
        ["remote_tree"] = Tree(pair.RemoteTree),
        ["effects"] = Pairs(pair.Effects.Select(e => new JsonObject { ["side"] = Json.Text(e.Side.ToString()), ["op"] = Json.Text(e.Operation.ToString()), ["path"] = Json.Text(e.Path), ["target"] = Json.Text(e.Target) })),
        ["notices"] = Pairs(pair.Notices.Select(n => new JsonObject { ["path"] = Json.Text(n.Path), ["cause"] = Json.Text(n.Cause.ToString()) })),
        ["repair_only"] = Json.Strings(pair.RepairOnly),
        ["pair_error"] = Json.Text(pair.PairError?.ToString()),
        ["same_stamp"] = Json.Strings(pair.SameStamp),
        ["based_without_need_hash"] = Json.Strings(pair.BasedWithoutNeedHash),
    }));

    private static JsonArray Keyed<T>(IReadOnlyDictionary<string, T>? values, Func<T, JsonNode?> value)
    {
        var array = new JsonArray();
        foreach (var pair in (values ?? new Dictionary<string, T>()).OrderBy(p => p.Key, StringComparer.Ordinal))
            array.Add(new JsonObject { ["key"] = Json.Text(pair.Key), ["value"] = value(pair.Value) });
        return array;
    }

    private static JsonArray Pairs<T>(IEnumerable<T> items) where T : JsonNode
    {
        var array = new JsonArray();
        foreach (var item in items) array.Add(item);
        return array;
    }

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

    private static void Op(Stimulus s, HashSet<string> tags)
    {
        switch (s.Operation)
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

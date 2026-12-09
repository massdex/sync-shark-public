using System.Text.Json.Nodes;
using SyncShark.Core.Contracts;
using SyncShark.Core.Decide;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Input→output vectors for the decision table (Decider), the move rule and the time rules.</summary>
internal static class DecideVectors
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.UnixEpoch.AddDays(1);
    private static readonly LocalFacts Pc = new(false, 1, 3, Stamp.UtcTicks);
    private static readonly RemoteFacts Cloud = new(false, "id", "rev", "base", 3, Stamp.ToUnixTimeSeconds());
    private static readonly BaseFacts Saved = new(false, 1, 3, Stamp.UtcTicks, "id", "rev", "base", 3, Stamp.ToUnixTimeSeconds());
    private static readonly ItemRow Synced = Row("DIR/FILE", "Dir/File", "File", "File", Pc, Cloud, Saved);

    public static JsonObject Build() => new()
    {
        ["decider"] = Deciders(),
        ["move_rule"] = Moves(),
        ["time_rules"] = Times(),
    };

    private static JsonArray Deciders()
    {
        var vectors = new JsonArray();
        var row = Synced;
        var local = row.Local!;
        var remote = row.Remote!;
        Add(vectors, "both gone", Input(row with { Local = null, Remote = null }));
        Add(vectors, "both gone, no base", Input(row with { Local = null, Remote = null, Base = null }));
        Add(vectors, "unchanged", Input(row));
        Add(vectors, "remote revision echo", Input(row with { Remote = remote with { Rev = "echo" } }));
        var pcEdit = local with { Size = local.Size + 1 };
        var cloudEdit = remote with { Hash = "edited", Modified = remote.Modified + 1 };
        Add(vectors, "pc edit", Input(row with { Local = pcEdit }));
        Add(vectors, "cloud edit", Input(row with { Remote = cloudEdit }));
        Add(vectors, "pc deleted", Input(row with { Local = null }));
        Add(vectors, "pc deleted, cloud edited", Input(row with { Local = null, Remote = cloudEdit }));
        Add(vectors, "pc deleted, remote id replaced", Input(row with { Local = null, Remote = remote with { Id = "replacement" } }));
        Add(vectors, "cloud deleted, pc edit", Input(row with { Local = pcEdit, Remote = null }));
        Add(vectors, "cloud deleted, pc id replaced", Input(row with { Local = local with { FileId = 2 }, Remote = null }));
        var deletion = Input(row with { Remote = null });
        Add(vectors, "cloud deleted needs hash", deletion);
        Add(vectors, "cloud deleted hash edited", deletion with { LocalHash = "edited" });
        Add(vectors, "cloud deleted hash base", deletion with { LocalHash = "base" });
        Add(vectors, "cloud deleted no remote hash", deletion with { Row = deletion.Row with { Base = row.Base! with { RemoteHash = null } } });
        var touched = Input(row with { Local = local with { MtimeTicks = local.MtimeTicks + 1 } });
        Add(vectors, "touched needs hash", touched);
        Add(vectors, "touched hash base", touched with { LocalHash = "base" });
        Add(vectors, "touched hash edited", touched with { LocalHash = "edited" });
        var unbased = Input(row with { Base = null });
        Add(vectors, "no base needs hash", unbased);
        Add(vectors, "no base hash base", unbased with { LocalHash = "base" });
        Add(vectors, "no base in whole range", unbased with { First = Whole() });
        Add(vectors, "no base, cloud deleted", unbased with { Row = unbased.Row with { Remote = null } });
        Add(vectors, "no base, pc deleted", unbased with { Row = unbased.Row with { Local = null } });
        var conflict = Input(row with { Local = pcEdit, Remote = cloudEdit });
        Add(vectors, "conflict local wins", conflict with { First = Whole(FirstRunPolicy.LocalWins) });
        Add(vectors, "conflict pc newer", conflict with { Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified - 1 } } });
        Add(vectors, "conflict tie", conflict with { Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified } } });
        Add(vectors, "conflict at now", conflict with { Now = Stamp });
        var equalEdits = Input(row with { Local = pcEdit, Remote = cloudEdit with { Size = pcEdit.Size } });
        Add(vectors, "equal edits need hash", equalEdits);
        Add(vectors, "equal edits hash edited", equalEdits with { LocalHash = "edited" });
        var first = conflict with { First = Whole(), Row = conflict.Row with { Base = null } };
        Add(vectors, "first conflict local wins", first with { First = Whole(FirstRunPolicy.LocalWins) });
        Add(vectors, "first conflict dropbox wins", first with { First = Whole(FirstRunPolicy.DropboxWins) });
        OnlineOnly(vectors, row);
        FoldersAndNames(vectors, row);
        History(vectors, deletion with { First = Whole(), IsDeletedName = true, Row = deletion.Row with { Base = null }, Clock = (TimeSpan.Zero, TimeSpan.Zero) });
        return vectors;
    }

    private static void OnlineOnly(JsonArray vectors, ItemRow row)
    {
        var local = row.Local!;
        var remote = row.Remote!;
        var wanted = Input(row) with { WantOnline = true };
        Add(vectors, "online wanted, unchanged", wanted);
        var touched = wanted with { Row = row with { Local = local with { MtimeTicks = local.MtimeTicks + 1 } } };
        Add(vectors, "online touched needs hash", touched);
        Add(vectors, "online touched hash base", touched with { LocalHash = remote.Hash });
        Add(vectors, "online touched hash edited", touched with { LocalHash = "edited" });
        Add(vectors, "online local capital", wanted with { Row = row with { LocalName = "FILE" } });
        foreach (var replacement in new[] { remote with { Id = "replacement" }, remote with { Rev = "next" } })
        {
            var replaced = row with { Remote = replacement };
            Add(vectors, "online replaced record", wanted with { Row = replaced });
            Add(vectors, "online replaced release", wanted with { Row = replaced with { Base = row.Base! with { RemoteId = replacement.Id, RemoteRev = replacement.Rev } } });
        }
        var rebuilt = row with { Local = local with { Cloud = FileAttributes.Offline, FileId = local.FileId + 1, MtimeTicks = local.MtimeTicks + 1 } };
        var pointer = Input(rebuilt) with { WantOnline = true };
        Add(vectors, "pointer needs hash", pointer);
        pointer = pointer with { LocalHash = remote.Hash };
        Add(vectors, "pointer matching record", pointer);
        Add(vectors, "pointer not wanted", pointer with { WantOnline = false });
        var deleted = pointer with { Row = rebuilt with { Remote = null } };
        Add(vectors, "pointer deleted needs hash", deleted with { LocalHash = null });
        Add(vectors, "pointer deleted", deleted);
        Add(vectors, "pointer deleted not wanted", deleted with { WantOnline = false });
        Add(vectors, "pointer deleted cloud cleared", deleted with { Row = deleted.Row with { Local = rebuilt.Local! with { Cloud = default } } });
        var edit = remote with { Hash = "edited", Rev = "next" };
        var incoming = pointer with { Row = rebuilt with { Remote = edit } };
        Add(vectors, "pointer incoming online", incoming);
        Add(vectors, "pointer incoming download", incoming with { WantOnline = false });
        Add(vectors, "online wanted cloud edited", wanted with { Row = row with { Remote = edit } });
        var arrival = wanted with { Row = row with { Local = null, Base = null } };
        Add(vectors, "online arrival", arrival);
        Add(vectors, "online arrival not wanted", arrival with { WantOnline = false });
        Add(vectors, "cloud deleted no base", Input(row with { Remote = null, Base = null }));
    }

    private static void FoldersAndNames(JsonArray vectors, ItemRow row)
    {
        var localFolder = row.Local! with { IsFolder = true };
        var remoteFolder = row.Remote! with { IsFolder = true };
        var savedFolder = row.Base! with { IsFolder = true };
        Add(vectors, "pc folder record", Input(row with { Local = localFolder }));
        Add(vectors, "cloud folder record", Input(row with { Remote = remoteFolder }));
        Add(vectors, "pc folder saved", Input(row with { Local = localFolder, Base = savedFolder }));
        Add(vectors, "saved folder unchanged", Input(row with { Base = savedFolder }) with { LocalHash = "base" });
        Add(vectors, "pc folder no base", Input(row with { Local = localFolder, Base = null }));
        var first = Input(row with { Remote = remoteFolder, Base = null }) with { First = Whole() };
        Add(vectors, "first cloud folder dropbox wins", first with { First = Whole(FirstRunPolicy.DropboxWins) });
        Add(vectors, "first cloud folder local wins", first with { First = Whole(FirstRunPolicy.LocalWins) });
        Add(vectors, "both folders", Input(row with { Local = localFolder, Remote = remoteFolder }));
        Add(vectors, "both folders remote name file", Input(row with { Local = localFolder, Remote = remoteFolder, RemoteName = "file", Base = null }));
        Add(vectors, "pc folder cloud gone", Input(row with { Local = localFolder, Remote = null, Base = savedFolder }));
        Add(vectors, "cloud folder only", Input(row with { Local = null, Remote = remoteFolder, Base = null }));
        Add(vectors, "local capital", Input(row with { LocalName = "FILE" }));
        Add(vectors, "remote capital", Input(row with { RemoteName = "file" }));
        Add(vectors, "local capital with hop", Input(row with { LocalName = "FILE", RemoteName = "File.hop" }));
        Add(vectors, "capitals differ", Input(row with { LocalName = "FILE", RemoteName = "file" }));
    }

    private static void History(JsonArray vectors, DecideInput input)
    {
        Add(vectors, "history needs deletion", input);
        var history = input with { Deletion = new(true, Stamp.AddSeconds(1), "base") };
        Add(vectors, "history needs hash", history);
        var matching = history with { LocalHash = "base" };
        Add(vectors, "history matching", matching);
        Add(vectors, "history edited", matching with { LocalHash = "edited" });
        Add(vectors, "history outside range", matching with { First = null });
        Add(vectors, "history not deleted name", matching with { IsDeletedName = false });
        Add(vectors, "history future now", matching with { Now = Stamp.AddSeconds(-1) });
        Add(vectors, "history no clock", matching with { Clock = null });
        Add(vectors, "history uncertainty", matching with { Clock = (TimeSpan.Zero, TimeSpan.FromSeconds(1)) });
        Add(vectors, "history not deleted", matching with { Deletion = new(false, Stamp.AddSeconds(1), "base") });
        Add(vectors, "history missing time", matching with { Deletion = new(true, null, "base") });
        Add(vectors, "history missing hash", matching with { Deletion = new(true, Stamp.AddSeconds(1), null) });
        var folder = input.Row with { Local = input.Row.Local! with { IsFolder = true } };
        Add(vectors, "history folder", input with { Row = folder });
        Add(vectors, "history folder kept", input with { Row = folder with { LastError = nameof(TextKey.InfoFolderKept) } });
        Add(vectors, "history folder kept child", input with { Row = folder with { LastError = $"{nameof(TextKey.InfoFolderKept)}\tchild" } });
        Ranges(vectors);
    }

    private static void Ranges(JsonArray vectors)
    {
        var newer = Cloud with { Hash = "other", Size = 4, Modified = Stamp.AddHours(1).ToUnixTimeSeconds() };
        var pcFolder = Pc with { IsFolder = true, Size = 0 };
        var cloudFolder = Cloud with { IsFolder = true, Rev = null, Hash = null };
        foreach (var a in Enum.GetValues<FirstRunPolicy>())
        foreach (var b in new[] { OneSidePolicy.KeepEverything, OneSidePolicy.RespectDeletes, OneSidePolicy.MatchExactly })
        {
            if (a == FirstRunPolicy.NewestWins && b == OneSidePolicy.MatchExactly) continue;
            var range = new FirstSyncRange("Dir", a, b);
            var tag = $"{a}+{b}";
            Add(vectors, tag + " both gone", In(RangeRow(null, null), range));
            Add(vectors, tag + " same size and second", In(RangeRow(Pc, Cloud), range));
            Add(vectors, tag + " differing file", In(RangeRow(Pc, newer), range));
            Add(vectors, tag + " pc file cloud folder", In(RangeRow(Pc, cloudFolder), range));
            Add(vectors, tag + " pc folder cloud file", In(RangeRow(pcFolder, newer), range));
            Add(vectors, tag + " pc only", In(RangeRow(Pc, null), range));
            Add(vectors, tag + " cloud only", In(RangeRow(null, Cloud), range));
            Add(vectors, tag + " pc folder only", In(RangeRow(pcFolder, null), range));
            Add(vectors, tag + " cloud folder only", In(RangeRow(null, cloudFolder), range));
            Add(vectors, tag + " unchanged survivor", In(RangeRow(Pc, null, Saved), range) with { LocalHash = "hash" });
            Add(vectors, tag + " changed survivor", In(RangeRow(Pc with { Size = 9 }, null, Saved), range));
            Add(vectors, tag + " one-side edit", In(RangeRow(Pc with { Size = 9 }, Cloud, Saved), range));
        }
        var deletedAt = Stamp.AddHours(2);
        var pcRow = RangeRow(Pc, null);
        DecideInput With(FirstSyncRange range, DateTimeOffset deleted) => In(pcRow, range) with { IsDeletedName = true, LocalHash = "hash", Deletion = new(true, deleted, "hash") };
        Add(vectors, "history whole pair after", With(new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), deletedAt));
        Add(vectors, "history before pc time", With(new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), Stamp.AddHours(-1)));
        Add(vectors, "history after since", With(new("Dir", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Stamp.AddHours(1)), deletedAt));
        Add(vectors, "history before since", With(new("Dir", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Stamp.AddHours(3)), deletedAt));
        Add(vectors, "history folder without since", With(new("Dir", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), deletedAt));
        Add(vectors, "history keep everything", With(new("", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything), deletedAt));
        var folder = In(RangeRow(Pc with { IsFolder = true }, null), new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)) with { IsDeletedName = true };
        Add(vectors, "history whole-pair folder", folder);
        Add(vectors, "history folder range", folder with { First = new("Dir", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Stamp) });
        var fromDropbox = new FirstSyncRange("Dir", FirstRunPolicy.DropboxWins, OneSidePolicy.CopyOnly);
        var fromPc = new FirstSyncRange("Dir", FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly);
        Add(vectors, "copyonly kept dropbox", In(RangeRow(null, Cloud), fromDropbox));
        Add(vectors, "copyonly kept pc", In(RangeRow(Pc, null), fromPc));
        Add(vectors, "copyonly wrong side", In(RangeRow(Pc, null), fromDropbox));
        Add(vectors, "copyonly different", In(RangeRow(Pc, Cloud with { Hash = "other", Size = 4 }), fromDropbox));
        Add(vectors, "copyonly file folder", In(RangeRow(Pc with { IsFolder = true }, Cloud), fromDropbox));
        Add(vectors, "copyonly restart record", In(RangeRow(Pc, Cloud, Saved), fromDropbox));
        Add(vectors, "copyonly needs hash", In(RangeRow(Pc with { MtimeTicks = Stamp.AddMinutes(5).UtcTicks }, Cloud), fromDropbox));
        Add(vectors, "outside range edit", In(RangeRow(Pc with { Size = 9 }, Cloud with { Hash = "e" }, Saved), null));
    }

    private static JsonArray Moves()
    {
        var vectors = new JsonArray();
        foreach (var movedOn in new[] { Side.Local, Side.Remote })
        {
            var local = movedOn == Side.Local;
            var source = Synced with { Local = local ? null : Synced.Local, Remote = local ? Synced.Remote : null };
            var to = Synced with { Key = "NEW", Path = "new", Local = local ? Synced.Local : null, Remote = local ? null : Synced.Remote, Base = null };
            AddMove(vectors, $"move {movedOn}", source, to, movedOn, false);
            AddMove(vectors, $"occupied {movedOn}", source, to with { Local = Synced.Local, Remote = Synced.Remote }, movedOn, false);
            var changed = local ? source with { Remote = Synced.Remote! with { Hash = "different" } } : source with { Local = Synced.Local! with { Size = Synced.Local!.Size + 1 } };
            AddMove(vectors, $"edited {movedOn}", changed, to, movedOn, false);
            AddMove(vectors, $"twice {movedOn}", source, to, movedOn, true);
            AddMove(vectors, $"deleted {movedOn}", source with { Local = null, Remote = null }, to, movedOn, false);
        }
        return vectors;
    }

    private static JsonArray Times()
    {
        var vectors = new JsonArray();
        var t = Stamp;
        var second = TimeSpan.FromSeconds(1);
        var now = t + second;
        AddTime(vectors, "whole seconds tie", () => Json.Text(TimeRules.Compare(t, t.AddTicks(1), now).ToString()));
        AddTime(vectors, "left newer", () => Json.Text(TimeRules.Compare(now, t, now).ToString()));
        AddTime(vectors, "right newer", () => Json.Text(TimeRules.Compare(t, now, now).ToString()));
        AddTime(vectors, "future unreliable", () => Json.Text(TimeRules.Compare(now.AddTicks(1), t, now).ToString()));
        var epoch = new DateTimeOffset(DateTime.FromFileTimeUtc(0));
        AddTime(vectors, "epoch unreliable", () => new JsonObject { ["epoch"] = JsonValue.Create(TimeRules.Unreliable(epoch, now)), ["after"] = JsonValue.Create(TimeRules.Unreliable(epoch.AddTicks(1), now)) });
        AddTime(vectors, "unknown clock", () => JsonValue.Create(TimeRules.DefinitelyDeletedLater(t, now, null)));
        var clock = (Offset: second, Uncertainty: second);
        var edge = t + clock.Offset + clock.Uncertainty;
        AddTime(vectors, "uncertainty endpoint", () => JsonValue.Create(TimeRules.DefinitelyDeletedLater(t, edge, clock)));
        AddTime(vectors, "beyond uncertainty", () => JsonValue.Create(TimeRules.DefinitelyDeletedLater(t, edge.AddTicks(1), clock)));
        return vectors;
    }

    private static void AddMove(JsonArray vectors, string id, ItemRow from, ItemRow to, Side movedOn, bool movedTwice)
    {
        var (move, note) = Decider.ForMove(from, to, movedOn, movedTwice);
        vectors.Add(new JsonObject
        {
            ["id"] = Json.Text(id),
            ["input"] = new JsonObject { ["from"] = RowJson(from), ["to"] = RowJson(to), ["moved_on"] = Json.Text(movedOn.ToString()), ["moved_twice"] = JsonValue.Create(movedTwice) },
            ["result"] = move is null ? new JsonObject { ["move"] = null, ["note"] = Json.Text(note) } : new JsonObject { ["move"] = StepJson(move), ["note"] = null },
        });
    }

    private static void AddTime(JsonArray vectors, string id, Func<JsonNode?> run)
    {
        var vector = new JsonObject { ["id"] = Json.Text(id) };
        try { vector["result"] = run(); } catch (Exception error) { vector["throws"] = Json.Text(error.GetType().Name); }
        vectors.Add(vector);
    }

    private static void Add(JsonArray vectors, string id, DecideInput input) => vectors.Add(new JsonObject
    {
        ["id"] = Json.Text(id),
        ["input"] = InputJson(input),
        ["result"] = StepJson(Decider.For(input)),
    });

    private static ItemRow Row(string key, string path, string? localName, string? remoteName, LocalFacts? local, RemoteFacts? remote, BaseFacts? @base) =>
        new(key, path, localName, remoteName, local, remote, @base, 0, null);
    private static ItemRow RangeRow(LocalFacts? local, RemoteFacts? remote, BaseFacts? @base = null) =>
        Row("dir/file", "Dir/File", local is null ? null : "File", remote is null ? null : "File", local, remote, @base);
    private static FirstSyncRange Whole(FirstRunPolicy differs = FirstRunPolicy.NewestWins, OneSidePolicy oneSide = OneSidePolicy.RespectDeletes) => new("", differs, oneSide);
    private static DecideInput Input(ItemRow row) => In(row, null);
    private static DecideInput In(ItemRow row, FirstSyncRange? range) => new(row, range, Stamp.AddDays(1), null, false, null, null, ".hop");

    private static JsonObject InputJson(DecideInput input) => new()
    {
        ["row"] = RowJson(input.Row),
        ["first"] = RangeJson(input.First),
        ["now"] = Json.Time(input.Now),
        ["local_hash"] = Json.Text(input.LocalHash),
        ["is_deleted_name"] = JsonValue.Create(input.IsDeletedName),
        ["deletion"] = input.Deletion is { } deletion ? new JsonObject { ["is_deleted"] = JsonValue.Create(deletion.IsDeleted), ["deleted_at"] = Json.Time(deletion.DeletedAt), ["last_hash"] = Json.Text(deletion.LastHash) } : null,
        ["clock"] = input.Clock is { } clock ? new JsonObject { ["offset"] = Json.Span(clock.Offset), ["uncertainty"] = Json.Span(clock.Uncertainty) } : null,
        ["case_rename_suffix"] = Json.Text(input.CaseRenameSuffix),
        ["want_online"] = Json.Flag(input.WantOnline),
    };

    private static JsonObject RowJson(ItemRow row) => new()
    {
        ["key"] = Json.Text(row.Key),
        ["path"] = Json.Text(row.Path),
        ["local_name"] = Json.Text(row.LocalName),
        ["remote_name"] = Json.Text(row.RemoteName),
        ["local"] = row.Local is { } local ? new JsonObject { ["is_folder"] = JsonValue.Create(local.IsFolder), ["file_id"] = Json.Ticks(local.FileId), ["size"] = Json.Ticks(local.Size), ["mtime_ticks"] = Json.Ticks(local.MtimeTicks), ["cloud"] = Json.Ticks((long)local.Cloud) } : null,
        ["remote"] = row.Remote is { } remote ? new JsonObject { ["is_folder"] = JsonValue.Create(remote.IsFolder), ["id"] = Json.Text(remote.Id), ["rev"] = Json.Text(remote.Rev), ["hash"] = Json.Text(remote.Hash), ["size"] = Json.Ticks(remote.Size), ["modified"] = Json.Ticks(remote.Modified) } : null,
        ["base"] = row.Base is { } @base ? new JsonObject
        {
            ["is_folder"] = JsonValue.Create(@base.IsFolder),
            ["local_file_id"] = Json.Ticks(@base.LocalFileId),
            ["local_size"] = Json.Ticks(@base.LocalSize),
            ["local_mtime_ticks"] = Json.Ticks(@base.LocalMtimeTicks),
            ["remote_id"] = Json.Text(@base.RemoteId),
            ["remote_rev"] = Json.Text(@base.RemoteRev),
            ["remote_hash"] = Json.Text(@base.RemoteHash),
            ["remote_size"] = Json.Ticks(@base.RemoteSize),
            ["remote_modified"] = Json.Ticks(@base.RemoteModified),
        } : null,
        ["tries"] = Json.Ticks(row.Tries),
        ["last_error"] = Json.Text(row.LastError),
    };

    private static JsonObject? RangeJson(FirstSyncRange? range) => range is null ? null : new JsonObject
    {
        ["path"] = Json.Text(range.Path), ["differs"] = Json.Text(range.Differs.ToString()), ["one_side"] = Json.Text(range.OneSide.ToString()), ["since"] = Json.Time(range.Since), ["scanned"] = Json.Flag(range.Scanned),
    };

    private static JsonObject StepJson(Step step) => new()
    {
        ["op"] = Json.Text(step.Op.ToString()),
        ["target"] = Json.Text(step.Target),
        ["note"] = Json.Text(step.Note),
        ["other_path"] = Json.Text(step.Other?.Path),
    };
}

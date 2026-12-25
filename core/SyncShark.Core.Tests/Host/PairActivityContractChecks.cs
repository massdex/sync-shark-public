using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

internal static class PairActivityContractChecks
{
    internal static Task Run()
    {
        static Check Of(string name, Action check) => new(name, () => { check(); return Task.CompletedTask; });
        return Check.All(
            Of(nameof(Visible_paths_publish), () => Visible_paths_publish(1)), Of(nameof(Visible_paths_publish) + " 1000", () => Visible_paths_publish(1000)),
            Of(nameof(Remaining_operation_is_visible_without_another_progress_event), Remaining_operation_is_visible_without_another_progress_event),
            Of(nameof(Visible_wait_and_scan_boundaries_publish), Visible_wait_and_scan_boundaries_publish),
            Of(nameof(Long_scan_shows_a_current_file), () => Long_scan_shows_a_current_file(1)), Of(nameof(Long_scan_shows_a_current_file) + " 1000", () => Long_scan_shows_a_current_file(1000)),
            Of(nameof(Repair_progress_outranks_the_journal), Repair_progress_outranks_the_journal),
            Of(nameof(Transfer_keeps_the_overall_plan), Transfer_keeps_the_overall_plan),
            Of(nameof(Ordinary_replies_carry_no_activity), Ordinary_replies_carry_no_activity),
            Of(nameof(Activity_survives_the_wire), Activity_survives_the_wire),
            Of(nameof(Display_paths_keep_the_upload_target), Display_paths_keep_the_upload_target),
            Of(nameof(Home_names_the_one_file_a_retry_waits_for), Home_names_the_one_file_a_retry_waits_for));
    }

    private static PairInfo Example => new(new("pair", "Example", @"C:\Example", "/Example", "dropbox", "account", new([], []), null, null), true, "Acting", 0, null);
    private static readonly PairActivityInfo Uploading = new(PairActivityKind.Upload, Side.Local, Side.Remote, "Report.txt", "report.txt",
        ItemCount: 12, ItemIndex: 3, BytesDone: 9, BytesTotal: 20);

    private static void Repair_progress_outranks_the_journal()
    {
        var slot = new PairActivitySlot(() => { }) { LocalReadToken = 1, JournalItems = 7, RepairItems = 45, RemoteReadToken = 1, ListingOrdinal = 3, RepairFolder = "Documents" };
        Check.Require(slot.Read() is { Kind: PairActivityKind.ReadBoth, ItemCount: 45, DropboxPage: 3, RepairFolder: "Documents" }, "Concurrent repair lost scan progress");
        slot.JournalItems = 8;
        Check.Require(slot.Read()?.ItemCount == 45, "A journal page replaced the repair walk total");
        slot.RepairFolder = null;
        Check.Require(slot.Read()?.ItemCount == 8, "Journal progress did not return after Repair");
    }

    private static void Transfer_keeps_the_overall_plan()
    {
        int wakes = 0;
        var slot = new PairActivitySlot(() => wakes++);
        slot.Phase = new(PairActivityKind.Apply, PlannedChanges: 12, ProcessedChanges: 2);
        using (slot.Enter(new(PairActivityKind.Upload, ReadPath: "Item", ItemIndex: 3, ItemCount: 8, BytesTotal: 20)))
        {
            Check.Require(slot.Read() is { PlannedChanges: 12, ProcessedChanges: 2, ItemIndex: 3, ItemCount: 8, ReadPath: "Item", BytesTotal: 20 }, "One transfer must retain its own batch ordinal and the overall plan");
            var before = wakes;
            slot.Phase = slot.Phase! with { ProcessedChanges = 3 };
            Check.Require(wakes == before + 1 && slot.Read() is { PlannedChanges: 12, ProcessedChanges: 3, ItemIndex: 3, ItemCount: 8, ReadPath: "Item", BytesTotal: 20 }, "Count change did not wake the same transfer");
            slot.Phase = slot.Phase! with { ProcessedChanges = 3 };
            Check.Require(wakes == before + 1, "An unchanged count signalled");
        }
        Check.Require(slot.Read() == slot.Phase, "A completed transfer must reveal the counted plan");
    }

    private static void Ordinary_replies_carry_no_activity()
    {
        using var legacy = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(Example, ApiWire.Json));
        Check.Require(!legacy.RootElement.TryGetProperty("activity", out _) &&
            legacy.RootElement.Deserialize<PairInfo>(ApiExchange.Reply) is { Activity: null },
            "A status without activity must keep the legacy reply shape");
        var query = new ActivityQuery(DateTime.Today, DateTime.Today.AddDays(1), ActivityFilter.FileChanges, "", [], []);
        using var request = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(new ActivityRequest(ActivityRead.Open, query), ApiWire.Json));
        Check.Require(request.RootElement.EnumerateObject().Select(p => p.Name).SequenceEqual(["action", "query"]), "Progress changed the ordinary history request");
        var line = new RunLine(1, "entry");
        using var recorded = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(line, ApiWire.Json));
        Check.Require(!recorded.RootElement.TryGetProperty("bytesDone", out _) && !recorded.RootElement.TryGetProperty("displayKey", out _), "Progress leaked into recorded lines");
    }

    private static void Activity_survives_the_wire()
    {
        var pair = Example;
        var retry = DateTimeOffset.UnixEpoch.AddSeconds(30);
        CheckWire(pair with { Activity = Uploading }, Uploading,
            """{"kind":"Upload","readSide":"Local","writeSide":"Remote","readPath":"Report.txt","writePath":"report.txt","itemCount":12,"itemIndex":3,"bytesDone":9,"bytesTotal":20}""");
        var move = new PairActivityInfo(PairActivityKind.Move, Side.Local, Side.Local, "A", "B") { IsFolder = false, Reason = "Changed on Dropbox" };
        CheckWire(pair with { Activity = move }, move, """{"isFolder":false,"reason":"Changed on Dropbox"}""");
        using var prior = JsonDocument.Parse("""{"kind":"Move","future":true}""");
        Check.Require(prior.RootElement.Deserialize<PairActivityInfo>(ApiExchange.Reply) is { Kind: PairActivityKind.Move, IsFolder: null, Reason: null }, "Unknown reply field or legacy activity broke status");
        try { ApiWire.Input<Empty>(prior.RootElement); throw new InvalidDataException("Unknown request fields were accepted"); }
        catch (JsonException) { }
        var wait = new PairActivityInfo(PairActivityKind.WaitForDropbox, RetryAtUtc: retry);
        CheckWire(pair with { Activity = wait }, wait,
            """{"kind":"WaitForDropbox","retryAtUtc":"1970-01-01T00:00:30+00:00"}""");
    }

    private static void Display_paths_keep_the_upload_target()
    {
        using var content = new MemoryStream();
        var upload = new UploadItem(content, "/Example/report.txt", null, new(false, 1, 20, 0));
        Check.Require(upload is { LocalRelativePath: null, RemoteRelativePath: null }, "Legacy uploads must default both paths to null");
        var named = upload with { LocalRelativePath = "Report.txt", RemoteRelativePath = "report.txt" };
        Check.Require(named.LocalRelativePath == Uploading.ReadPath && named.RemoteRelativePath == Uploading.WritePath &&
            named.RemotePath == upload.RemotePath && ReferenceEquals(named.Content, upload.Content),
            "Relative display paths must not replace the upload destination or stream");
    }

    private static void Visible_paths_publish(int count)
    {
        int changes = 0;
        var slot = new PairActivitySlot(() => changes++) { LocalReadToken = 1, RemoteReadToken = 1 };
        for (int i = 0; i < count; i++)
        {
            using var pc = slot.At(PairActivityKind.ReadLocal, "Folder/A");
            using (var cloud = slot.At(PairActivityKind.CheckRemote, "/Pair/B"))
            {
                pc.Dispose();
                Check.Require(slot.Read()?.ReadPath == "/Pair/B", "Another reader cleared the current item");
            }
            Check.Require(slot.Read()?.ReadPath == "Folder/A", "The file that woke watchers must stay readable until the next boundary");
        }
        Check.Require(changes == 3, "Only the first item after a boundary may wake; later items update the snapshot only");
        slot.Phase = new(PairActivityKind.Compare, ItemCount: count);
        var initial = changes;
        for (int i = 0; i < count; i++)
        {
            using var plan = slot.At(PairActivityKind.Compare, "Folder/C");
            using var scan = slot.At(PairActivityKind.ReadLocal, "Folder/D");
            Check.Require(slot.Read()?.ReadPath == "Folder/C", "A background scan replaced the planned item");
        }
        slot.Phase = new(PairActivityKind.Apply, PlannedChanges: count);
        for (int i = 0; i < count; i++)
        {
            using (var save = slot.Enter(new(PairActivityKind.Record, ItemCount: count))) using (var row = slot.At(PairActivityKind.Record, "Folder/E"))
                Check.Require(slot.Read()?.WritePath == "Folder/E", "Wrong item during saving");
            using var upload = slot.Enter(new(PairActivityKind.Upload));
            upload.Update(i);
        }
        Check.Require(changes == initial + 2 + 5 * count, "Expected the operation boundaries and one item after each, not every item");
    }

    // A Repair walk has no operations: each saved batch must wake once and the next file read must reach Home.
    private static void Long_scan_shows_a_current_file(int items)
    {
        const int batches = 3;
        var seen = new List<string?>();
        PairActivitySlot? slot = null;
        slot = new PairActivitySlot(() => seen.Add(slot!.Read()?.ReadPath));
        slot.RepairFolder = "Folder";
        slot.LocalReadToken++;
        for (int b = 0; b < batches; b++)
        {
            for (int i = 0; i < items; i++) using (slot.At(PairActivityKind.ReadLocal, $"Folder/{b}/{i}")) { }
            slot.RepairItems = (b + 1L) * items;
        }
        Check.Require(seen.Count == 1 + 2 * batches, "A scan must wake per batch and per first file after it, not per file");
        for (int b = 0; b < batches; b++) Check.Require(seen.Contains($"Folder/{b}/0"), "Home never saw the file being scanned in batch " + b);
    }

    private static void Remaining_operation_is_visible_without_another_progress_event()
    {
        int wakes = 0;
        var slot = new PairActivitySlot(() => wakes++) { Phase = new(PairActivityKind.Apply) };
        using var first = slot.Enter(new(PairActivityKind.Download, ReadPath: "first.txt"));
        var firstVisible = wakes;
        using var second = slot.Enter(new(PairActivityKind.Upload, ReadPath: "second.txt", BytesTotal: 10));
        second.Update(3);
        Check.Require(slot.Operation?.ReadPath == "first.txt", "The first transfer is still running");
        Check.Require(wakes == firstVisible, "Hidden sibling start/bytes signalled");
        first.Dispose();
        Check.Require(slot.Operation?.ReadPath == "second.txt" && slot.BytesDone == 3, "A stalled transfer disappeared with its sibling");
        first.Dispose();
        Check.Require(wakes == firstVisible + 1, "Duplicate disposal signalled");
        second.Dispose();
        Check.Require(wakes == firstVisible + 2 && slot.Read()?.Kind == PairActivityKind.Apply, "Phase not revealed");
        Check.Require(slot.Operation == null && slot.BytesDone == null, "An ended file survived its scope");
    }

    private static void Visible_wait_and_scan_boundaries_publish()
    {
        var changes = 0;
        var slot = new PairActivitySlot(() => changes++) { Phase = new(PairActivityKind.Idle) };
        var initial = changes;
        slot.LocalReadToken++;
        slot.LocalReadToken--;
        Check.Require(changes == initial + 2, "Visible local scan boundaries did not wake");
        slot.RemoteReadToken++;
        slot.RemoteReadToken--;
        slot.Wait = new(PairActivityKind.WaitForDropbox);
        slot.Wait = null;
        Check.Require(changes == initial + 6, "A coarse-idle scan or slowdown did not wake status watchers");
        slot.Phase = new(PairActivityKind.WaitForObservations);
        var due = DateTimeOffset.UnixEpoch;
        slot.Wait = new(PairActivityKind.WaitForRetry, RetryAtUtc: due);
        var visibleWait = changes;
        slot.Wait = slot.Wait! with { RetryAtUtc = due };
        Check.Require(changes == visibleWait, "Identical wait deadline signalled");
        slot.Wait = slot.Wait! with { RetryAtUtc = due.AddSeconds(1) };
        Check.Require(changes == visibleWait + 1, "Rescheduled wait did not signal");
        using (slot.Enter(new(PairActivityKind.Download)))
        {
            var hidden = changes;
            slot.Wait = slot.Wait! with { RetryAtUtc = due.AddSeconds(2) };
            slot.RemoteReadToken++;
            slot.ListingOrdinal++;
            Check.Require(changes == hidden, "Hidden deadline or scan page signalled");
        }
        Check.Require(slot.Read()?.RetryAtUtc == due.AddSeconds(2), "Finishing the foreground operation lost the latest retry");
        slot.RemoteReadToken--;
        slot.Wait = null;
        slot.Phase = new(PairActivityKind.Compare);
        var comparing = changes;
        slot.Phase = new(PairActivityKind.Apply);
        using var upload = slot.Enter(new(PairActivityKind.Upload));
        upload.Update(3);
        Check.Require(changes == comparing + 2, "Compare, Apply and upload are distinct; bytes do not signal");
    }

    private static void Home_names_the_one_file_a_retry_waits_for()
    {
        var now = DateTimeOffset.UnixEpoch;
        var file = new PairActivityInfo(PairActivityKind.WaitForRetry, ReadPath: "Folder/Report.txt", RetryAtUtc: now.AddSeconds(4)) { IsFolder = false };
        var slot = new PairActivitySlot();
        HomeActivityCard Card(PairActivityInfo phase, DateTimeOffset at)
        {
            slot.Phase = phase;
            return HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = slot.Read() }, at, "This PC", "PC")!;
        }
        // The seconds come first: both screens cut a long line at its end.
        Check.Require(Card(file, now) is { Headline: "Waiting to retry", ProgressText: "Retry in 4 s; Report.txt", ProgressName: null, Percent: 0 }, "The one waiting file was not named beside its next try");
        Check.Require(Card(file, now.AddSeconds(4)).ProgressText == "Report.txt", "The file lost its name while its try was starting");
        PairActivityInfo[] unnamed =
        [
            file with { ReadPath = null, IsFolder = null }, // Several files wait: only the time is known.
            file with { ReadPath = "/Example", IsFolder = null }, // The Dropbox folder could not be listed.
            file with { ReadPath = @"C:\Example", IsFolder = null, WaitReason = "missing" }, // The local folder is gone.
            file with { IsFolder = true },
            file with { Kind = PairActivityKind.WaitForDropbox },
        ];
        foreach (var wait in unnamed)
            Check.Require(Card(wait, now).ProgressText == "Retry in 4 s", "A wait that is not for one file changed: " + wait);
        Check.Require(Card(new(PairActivityKind.Idle), now).ProgressText == null, "The name stayed after the retry");
    }

    private static void CheckWire(PairInfo pair, PairActivityInfo expected, string expectedJson)
    {
        using var wire = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(pair, ApiWire.Json));
        using var fixture = JsonDocument.Parse(expectedJson);
        var actual = wire.RootElement.GetProperty("activity");
        if (expected.Reason == null && expected.IsFolder == null)
            Check.Require(!actual.TryGetProperty("reason", out _) && !actual.TryGetProperty("isFolder", out _), "Absent item facts changed legacy replies");
        foreach (var field in fixture.RootElement.EnumerateObject())
            Check.Require(actual.GetProperty(field.Name).GetRawText() == field.Value.GetRawText(), "Unexpected wire value: " + field.Name);
        Check.Require(wire.RootElement.Deserialize<PairInfo>(ApiExchange.Reply)?.Activity == expected,
            "Activity must round-trip through the existing API reply options");
    }
}

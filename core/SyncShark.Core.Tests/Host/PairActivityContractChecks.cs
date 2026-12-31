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
            Of(nameof(Retry_shows_when_a_scan_reads_Dropbox), Retry_shows_when_a_scan_reads_Dropbox),
            Of(nameof(Long_scan_shows_a_current_file), () => Long_scan_shows_a_current_file(1)), Of(nameof(Long_scan_shows_a_current_file) + " 1000", () => Long_scan_shows_a_current_file(1000)),
            Of(nameof(Repair_progress_outranks_the_journal), Repair_progress_outranks_the_journal),
            Of(nameof(Transfer_keeps_the_overall_plan), Transfer_keeps_the_overall_plan),
            Of(nameof(The_start_of_a_Repair_stays_until_the_pair_rests), The_start_of_a_Repair_stays_until_the_pair_rests),
            Of(nameof(Wait_keeps_progress), Wait_keeps_progress),
            Of(nameof(Home_counts_the_files_that_move), Home_counts_the_files_that_move),
            Of(nameof(Home_counts_the_named_number), Home_counts_the_named_number),
            new(nameof(An_upload_counts_no_file_that_waits), An_upload_counts_no_file_that_waits),
            Of(nameof(Ordinary_replies_carry_no_activity), Ordinary_replies_carry_no_activity),
            Of(nameof(Activity_survives_the_wire), Activity_survives_the_wire),
            Of(nameof(Display_paths_keep_the_upload_target), Display_paths_keep_the_upload_target),
            Of(nameof(Home_names_the_one_file_a_retry_waits_for), Home_names_the_one_file_a_retry_waits_for),
            Of(nameof(A_scan_names_its_folder_and_no_file), A_scan_names_its_folder_and_no_file),
            Of(nameof(A_difference_belongs_to_the_named_item_and_wakes_nobody), A_difference_belongs_to_the_named_item_and_wakes_nobody));
    }

    private static PairInfo Example => new(new("pair", "Example", @"C:\Example", "/Example", "dropbox", "account", new([], []), null, null), true, "Acting", 0, null);
    private static readonly PairActivityInfo Uploading = new(PairActivityKind.Upload, Side.Local, Side.Remote, "Report.txt", "report.txt",
        ItemCount: 12, ItemIndex: 3, BytesDone: 9, BytesTotal: 20);

    private static void Repair_progress_outranks_the_journal()
    {
        var slot = new PairActivitySlot(() => { }) { LocalReadToken = 1, JournalItems = 7, RemoteReadToken = 1, ListingOrdinal = 3, Attempt = new(PairActivityKind.Starting, RepairFolder: "Documents", RepairLocalRows: 45) };
        Check.Require(slot.Read() is { Kind: PairActivityKind.ReadBoth, ItemCount: 45, DropboxPage: 3, RepairFolder: "Documents" }, "Concurrent repair lost scan progress");
        slot.JournalItems = 8;
        Check.Require(slot.Read()?.ItemCount == 45, "A journal page replaced the repair walk total");
        slot.Attempt = null;
        Check.Require(slot.Read()?.ItemCount == 8, "Journal progress did not return after Repair");
    }

    private static void The_start_of_a_Repair_stays_until_the_pair_rests()
    {
        var wakes = 0;
        var began = DateTimeOffset.UnixEpoch;
        var slot = new PairActivitySlot(() => wakes++, new(PairActivityKind.Starting, RepairStartedAtUtc: began));
        string? Running() => HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = slot.Read() }, began.AddMinutes(6), "This PC", "PC")!.Running;
        foreach (var kind in new[] { PairActivityKind.Compare, PairActivityKind.Apply, PairActivityKind.WaitForRetry })
        {
            slot.SetPhase(kind, 1);
            Check.Require(slot.Read()?.RepairStartedAtUtc == began, "The start was lost at " + kind);
            Check.Require(Running() == "Running for 6 min", "The card has no time at " + kind);
        }
        using (slot.Enter(new(PairActivityKind.Upload))) Check.Require(slot.Read()?.RepairStartedAtUtc == began, "A transfer hid the start");
        var before = wakes;
        slot.Phase = new(PairActivityKind.Idle);
        Check.Require(slot.Read()?.RepairStartedAtUtc == null && wakes == before + 1, "The rest of the pair kept the start or woke more than once");
        Check.Require(Running() == null, "The card of a pair at rest has a time");
        slot.SetPhase(PairActivityKind.Apply, 1);
        Check.Require(slot.Read()?.RepairStartedAtUtc == null, "A later change got the old start");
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

    private static void Wait_keeps_progress()
    {
        var wakes = 0;
        var slot = new PairActivitySlot(() => wakes++);
        var now = DateTimeOffset.UnixEpoch;
        slot.Phase = new(PairActivityKind.Apply, PlannedChanges: 5, ProcessedChanges: 2);
        slot.Wait = new(PairActivityKind.WaitForDropbox, RetryAtUtc: now.AddSeconds(4));
        var before = wakes;
        slot.Phase = slot.Phase with { PlannedChanges = 6 };
        var card = HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = slot.Read() }, now, "This PC", "PC");
        Check.Require(wakes == before + 1 && card is { ProgressText: "Retrying in 4 s; 2 of 6", ProgressName: "2 of 6 plan items processed" }
            && card.Percent == 100 * (2d / 6), "A new total did not reach the waiting card: " + card);
        slot.Phase = new(PairActivityKind.Idle);
        Check.Require(slot.Read() is { PlannedChanges: null, ProcessedChanges: null }, "Idle kept the previous count");
    }

    // The files end in another order than they began: the oldest that still runs is named, with its own bytes.
    private static void Home_counts_the_files_that_move()
    {
        var wakes = 0;
        var slot = new PairActivitySlot(() => wakes++);
        var before = PairActivitySlot.Current.Value;
        PairActivitySlot.Current.Value = slot;
        (PairActivitySlot.WorkingFile File, PairActivitySlot.OperationScope Shown) Begin(PairActivityKind kind, Op op, string path, long done)
        {
            var file = new PairActivitySlot.WorkingFile();
            file.Start(op, path, total: 1024);
            var shown = slot.Enter(new(kind, WritePath: path, BytesTotal: 1024));
            file.Update(done);
            shown.Update(done);
            return (file, shown);
        }
        void End((PairActivitySlot.WorkingFile File, PairActivitySlot.OperationScope Shown) ended)
        {
            ended.Shown.Dispose();
            ended.File.Dispose();
        }
        void Says(string headline, string name, long bytes)
        {
            var activity = slot.Read()!;
            Check.Require((activity.WritePath, activity.BytesDone) == (name, bytes), $"Expected {name}, {bytes}: {activity}");
            var card = HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = activity }, DateTimeOffset.UnixEpoch, "This PC", "PC")!;
            Check.Require((card.Headline, card.Note, card.Contents) == (headline, null, null), $"Expected {headline} and no file: {card}");
        }
        try
        {
            var first = Begin(PairActivityKind.Download, Op.Download, "First.txt", 0);
            Says("Downloading 1 file", "First.txt", 0);
            var told = wakes;
            first.File.Update(256);
            first.Shown.Update(256);
            var second = Begin(PairActivityKind.Download, Op.Keep, "Second.txt", 512);
            var third = Begin(PairActivityKind.Download, Op.Download, "Third.txt", 768);
            var waiting = Begin(PairActivityKind.Download, Op.Download, "Waiting.txt", 0);
            var sent = Begin(PairActivityKind.Upload, Op.Upload, "Sent.txt", 512);
            Check.Require(wakes == told, "A new number alone woke the watchers");
            Says("Downloading 4 files", "First.txt", 256);
            End(second);
            Says("Downloading 3 files", "First.txt", 256);
            End(first);
            Says("Downloading 2 files", "Third.txt", 768);
            End(third);
            End(waiting);
            Says("Uploading 1 file", "Sent.txt", 512);
            End(sent);

            using var deletion = new PairActivitySlot.WorkingFile();
            deletion.Start(Op.DeleteLocal, "Removed.txt");
            first = Begin(PairActivityKind.Download, Op.Download, "First.txt", 0);
            second = Begin(PairActivityKind.Download, Op.Download, "Second.txt", 0);
            third = Begin(PairActivityKind.Download, Op.Download, "Third.txt", 0);
            Says("Downloading 3 files", "First.txt", 0);
            End(first);
            Says("Downloading 2 files", "Second.txt", 0);
            End(second);
            End(third);
        }
        finally { PairActivitySlot.Current.Value = before; }
    }

    private static void Home_counts_the_named_number()
    {
        var wakes = 0;
        var slot = new PairActivitySlot(() => wakes++);
        PairActivitySlot.Current.Value = slot;
        var shown = slot.Enter(new(PairActivityKind.Move, Side.Local, Side.Local, "A", "B"));
        var hidden = slot.Enter(new(PairActivityKind.Move, Side.Remote, Side.Remote, "C", "D", 5));
        Check.Require(slot.Read() is { ItemCount: null } && wakes == 1, "Hidden move woke");
        hidden.Dispose();
        Check.Require(slot.Read() is { ItemCount: null } && wakes == 1, "Hidden move end woke");
        shown.Dispose();
        using var group = slot.Enter(new(PairActivityKind.Upload, ItemCount: 12));
        var files = Array.ConvertAll(new int[13], _ => new PairActivitySlot.WorkingFile());
        Array.ForEach(files, f => f.Start(Op.Upload, "F", total: 1));
        files[0].Update(1);
        Check.Require(slot.Read()?.ItemCount == 12, "One moved file replaced the named 12");
        Array.ForEach(files, f => f.Update(1));
        Check.Require(slot.Read()?.ItemCount == 13, "13 moved files showed fewer than 13");
    }

    private static async Task An_upload_counts_no_file_that_waits()
    {
        var slot = new PairActivitySlot();
        var before = PairActivitySlot.Current.Value;
        PairActivitySlot.Current.Value = slot;
        string? headline = null;
        using var http = new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire((_, _) =>
        {
            headline ??= HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = slot.Read() }, DateTimeOffset.UnixEpoch, "This PC", "PC")!.Headline;
            throw new HttpRequestException("offline");
        }));
        UploadItem Item(string name) => new(new MemoryStream([1]), "/" + name, null, new(false, 1, 1, DateTime.UnixEpoch.Ticks), name, name, new());
        try { await Dropbox.DropboxProviderChecks.Provider(http).UploadAsync([Item("First.txt"), Item("Second.txt")], default); }
        finally { PairActivitySlot.Current.Value = before; }
        Check.Require(headline == "Uploading 1 file", "The files of the batch that wait were counted: " + headline);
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
        var scan = new PairActivityInfo(PairActivityKind.ReadBoth, RepairLocalRows: 0, RepairRemoteRows: 5, RepairLocalComplete: true, RepairRemoteComplete: false,
            RepairStartedAtUtc: DateTimeOffset.UnixEpoch, RepairFirstSync: true);
        CheckWire(pair with { Activity = scan }, scan,
            """{"repairLocalRows":0,"repairRemoteRows":5,"repairLocalComplete":true,"repairRemoteComplete":false,"repairStartedAtUtc":"1970-01-01T00:00:00+00:00","repairFirstSync":true}""");
        Check.Require(!JsonSerializer.Serialize(pair with { Activity = Uploading }, ApiWire.Json).Contains("repairLocal", StringComparison.Ordinal), "Unknown Repair facts are sent");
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
        slot.Attempt = new(PairActivityKind.Starting, RepairFolder: "Folder");
        slot.LocalReadToken++;
        for (int b = 0; b < batches; b++)
        {
            for (int i = 0; i < items; i++) using (slot.At(PairActivityKind.ReadLocal, $"Folder/{b}/{i}")) { }
            slot.Attempt = slot.Attempt! with { RepairLocalRows = (b + 1L) * items };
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

    // A wait for a retry shows while Dropbox is read even in a Starting scan; a reading of the PC alone stays shown.
    private static void Retry_shows_when_a_scan_reads_Dropbox()
    {
        var changes = 0;
        var slot = new PairActivitySlot(() => changes++) { Phase = new(PairActivityKind.Starting) };
        var due = DateTimeOffset.UnixEpoch.AddSeconds(5);
        slot.Wait = new(PairActivityKind.WaitForRetry, RetryAtUtc: due);
        slot.LocalReadToken++;
        Check.Require(slot.Read() is { Kind: PairActivityKind.ReadLocal }, "A waiting retry hid the reading of the PC alone");
        var before = changes;
        slot.RemoteReadToken++;
        Check.Require(slot.Read() is { Kind: PairActivityKind.WaitForRetry, RetryAtUtc: var time } && time == due,
            "The reading of Dropbox hid the waiting retry: " + slot.Read());
        Check.Require(changes == before + 1, "Showing the wait with the Dropbox reading did not wake the watchers once");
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
        Check.Require(Card(file with { WaitReason = "Hidden" }, now) is { Headline: "Waiting to retry", Note: "Report.txt", Contents: "Folder/Report.txt", Reason: null, ProgressText: "Retrying in 4 s", ProgressName: null, Percent: 0 }, "The one waiting file was not named beside its next try");
        Check.Require(Card(file, now.AddSeconds(4)) is { Note: "Report.txt", ProgressText: null }, "The file lost its name while its try was starting");
        PairActivityInfo[] unnamed =
        [
            file with { ReadPath = null, IsFolder = null }, // Several files wait: only the time is known.
            file with { ReadPath = "/Example", IsFolder = null }, // The Dropbox folder could not be listed.
            file with { ReadPath = @"C:\Example", IsFolder = null, WaitReason = "missing" }, // The local folder is gone.
            file with { IsFolder = true },
        ];
        foreach (var wait in unnamed)
            Check.Require(Card(wait, now) is { ProgressText: "Retrying in 4 s", Note: null } card && card.Reason == wait.WaitReason, "A wait that is not for one file named one or lost its reason: " + wait);
        Check.Require(Card(new(PairActivityKind.Idle), now) is { ProgressText: null, Note: null }, "The name stayed after the retry");
    }

    // While a folder is scanned, the reader of the changes can lend its file to the same place.
    private static void A_scan_names_its_folder_and_no_file()
    {
        HomeActivityCard Card(PairActivityInfo? attempt, PairActivityKind reader)
        {
            var slot = new PairActivitySlot { Attempt = attempt, LocalReadToken = 1, RemoteReadToken = 1 };
            using var reading = slot.At(reader, "Letter.docx");
            return HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = slot.Read() }, DateTimeOffset.UnixEpoch, "This PC", "PC")!;
        }
        // A walk of this device alone is no Repair to the user; a first sync and a folder keep their title.
        foreach (var (folder, remote, first, headline) in new (string, long?, bool, string)[] { ("Photos", 2, false, "Repair: Photos"), (@"C:\Example", 2, false, "Repair"),
            (@"C:\Example", null, false, "Checking PC changes"), (@"C:\Example", null, true, "First Sync"), ("Photos", null, false, "Repair: Photos") })
        {
            var card = Card(new(PairActivityKind.Starting, RepairFolder: folder, RepairLocalRows: 1, RepairRemoteRows: remote, RepairFirstSync: first), PairActivityKind.ReadLocal);
            Check.Require(card is { Note: null, Contents: null, Reason: null, Local.ProgressText: "1 found so far" } && card.Remote?.ProgressText == (remote == null ? null : "2 found so far") && card.Headline == headline,
                $"The scan of '{folder}', of Dropbox too={remote != null}, first={first}, says: {card}");
        }
        Check.Require(Card(null, PairActivityKind.ReadLocal) is { Note: "Letter.docx", Reason: "Change journal; Change list", Local: null, Remote: null }, "A read of both change lists does not name them");
    }

    private static void A_difference_belongs_to_the_named_item_and_wakes_nobody()
    {
        var wakes = 0;
        var slot = new PairActivitySlot(() => wakes++);
        void Shows(string? path, string? reason)
        {
            var card = HomeActivityCard.Summary(Example with { CurrentLog = "log", Activity = slot.Read() }, DateTimeOffset.UnixEpoch, "This PC", "PC")!;
            Check.Require(card.Note == path && card.Reason == reason, $"Expected {path} because of {reason}: {card}");
        }
        slot.SetPhase(PairActivityKind.Compare, 3);
        using (var first = slot.At(PairActivityKind.Compare, "First.txt"))
        {
            Shows("First.txt", null);
            var before = wakes;
            first.Explain(TextKey.ReasonEditedLocal);
            Check.Require(wakes == before, "A difference woke the watchers");
            Shows("First.txt", "Edited on This PC");
        }
        Shows("First.txt", "Edited on This PC");
        using (var second = slot.At(PairActivityKind.Compare, "Second.txt"))
        {
            Shows("Second.txt", null);
            second.Explain(TextKey.ReasonChangedBoth);
            Shows("Second.txt", "Changed on This PC and Dropbox");
        }
        Shows("First.txt", "Edited on This PC");
        slot.SetPhase(PairActivityKind.Apply, 3);
        Shows(null, null);
        slot.SetPhase(PairActivityKind.Compare, 1);
        using (slot.At(PairActivityKind.Compare, "Third.txt")) Shows("Third.txt", null);
        Shows("Third.txt", null);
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

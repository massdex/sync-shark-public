using System.Text.Json;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Host;

internal static class PairActivityContractChecks
{
    internal static Task Run()
    {
        Paths_are_sampled_without_signals(1); Paths_are_sampled_without_signals(1000);
        Remaining_operation_is_visible_without_another_progress_event();
        Wait_and_idle_scans_wake_status_without_per_file_events();
        var slot=new PairActivitySlot {LocalReadToken=1,JournalItems=7,RepairItems=45,RemoteReadToken=1,ListingOrdinal=3,RepairFolder="Documents"};
        Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot) is {Kind:PairActivityKind.ReadBoth,ItemCount:45,DropboxPage:3,RepairFolder:"Documents"},"Concurrent repair lost scan progress");
        slot.JournalItems=8;
        Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)?.ItemCount==45,"A journal page replaced the repair walk total");
        slot.RepairFolder=null;
        Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)?.ItemCount==8,"Journal progress did not return after Repair");
        slot.Phase=new(PairActivityKind.Apply,PlannedChanges:12,ProcessedChanges:2);
        using(slot.Enter(new(PairActivityKind.Upload,ReadPath:"Item",ItemIndex:3,ItemCount:8,BytesTotal:20))) {
            Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot) is {PlannedChanges:12,ProcessedChanges:2,ItemIndex:3,ItemCount:8,ReadPath:"Item",BytesTotal:20},"One transfer must retain its own batch ordinal and the overall plan");
        }
        Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)==slot.Phase,"A completed transfer must reveal the counted plan");
        var definition = new PairDef("pair", "Example", true, @"C:\Example", "/Example", "dropbox", "account",
            new([], []), FirstRunPolicy.LocalWins, false, null, null);
        var pair = new PairInfo(definition, true, "Acting", 0, null);
        using var legacy = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(pair, ApiWire.Json));
        Check.Require(!legacy.RootElement.TryGetProperty("activity", out _) &&
            legacy.RootElement.Deserialize<PairInfo>(ApiExchange.Reply) is { Activity: null },
            "A status without activity must keep the legacy reply shape");

        var retry = DateTimeOffset.UnixEpoch.AddSeconds(30);
        var activity = new PairActivityInfo(PairActivityKind.Upload, Side.Local, Side.Remote, "Report.txt", "report.txt",
            ItemCount: 12, ItemIndex: 3, BytesDone: 9, BytesTotal: 20);
        CheckWire(pair with { Activity = activity }, activity,
            """{"kind":"Upload","readSide":"Local","writeSide":"Remote","readPath":"Report.txt","writePath":"report.txt","itemCount":12,"itemIndex":3,"bytesDone":9,"bytesTotal":20}""");
        var wait = new PairActivityInfo(PairActivityKind.WaitForDropbox, RetryAtUtc: retry);
        CheckWire(pair with { Activity = wait }, wait,
            """{"kind":"WaitForDropbox","retryAtUtc":"1970-01-01T00:00:30+00:00"}""");

        using var content = new MemoryStream();
        var upload = new UploadItem(content, "/Example/report.txt", null, new(false, 1, 20, 0));
        Check.Require(upload is { LocalRelativePath: null, RemoteRelativePath: null }, "Legacy uploads must default both paths to null");
        var named = upload with { LocalRelativePath = "Report.txt", RemoteRelativePath = "report.txt" };
        Check.Require(named.LocalRelativePath == activity.ReadPath && named.RemoteRelativePath == activity.WritePath &&
            named.RemotePath == upload.RemotePath && ReferenceEquals(named.Content, upload.Content),
            "Relative display paths must not replace the upload destination or stream");
        return Task.CompletedTask;
    }

    private static void Paths_are_sampled_without_signals(int count) {
        int changes=0; var slot=new PairActivitySlot(()=>changes++) { LocalReadToken=1, RemoteReadToken=1 };
        for(int i=0;i<count;i++) {
            using var pc=slot.At(PairActivityKind.ReadLocal,"Folder/A");
            using(var cloud=slot.At(PairActivityKind.CheckRemote,"/Pair/B")) {
                pc.Dispose();
                Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)?.ReadPath=="/Pair/B","Another reader cleared the current item");
            }
            Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)?.ReadPath==null,"A finished reader left a stale file");
        }
        slot.Phase=new(PairActivityKind.Compare,ItemCount:count); var initial=changes;
        for(int i=0;i<count;i++) {
            using var plan=slot.At(PairActivityKind.Compare,"Folder/C"); using var scan=slot.At(PairActivityKind.ReadLocal,"Folder/D");
            Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)?.ReadPath=="Folder/C","A background scan replaced the planned item");
        }
        slot.Phase=new(PairActivityKind.Apply,PlannedChanges:count);
        for(int i=0;i<count;i++) {
            using(var save=slot.Enter(new(PairActivityKind.Record,ItemCount:count))) using(var row=slot.At(PairActivityKind.Record,"Folder/E"))
                Check.Require(global::SyncShark.Core.Loop.PairActivitySnapshot.Read(slot)?.WritePath=="Folder/E","Wrong item during saving");
            using var upload=slot.Enter(new(PairActivityKind.Upload)); upload.Update(i,false);
        }
        Check.Require(initial==1 && changes==initial,"Item changes raised a status signal");
        Console.WriteLine($"scopes={count} additional_status_signals={changes-initial}");
    }

    private static void Remaining_operation_is_visible_without_another_progress_event()
    {
        var slot = new PairActivitySlot {Phase = new(PairActivityKind.Apply)};
        using var first = slot.Enter(new(PairActivityKind.Download, ReadPath:"first.txt"));
        using var second = slot.Enter(new(PairActivityKind.Upload, ReadPath:"second.txt", BytesTotal:10));
        second.Update(3,false);
        Check.Require(slot.Operation?.ReadPath=="first.txt", "The first transfer is still running");
        first.Dispose();
        Check.Require(slot.Operation?.ReadPath=="second.txt" && slot.BytesDone==3, "A stalled transfer disappeared with its sibling");
        second.Dispose();
        Check.Require(slot.Operation==null && slot.BytesDone==null, "An ended file survived its scope");
    }

    private static void Wait_and_idle_scans_wake_status_without_per_file_events()
    {
        var changes=0; var slot=new PairActivitySlot(()=>changes++) {Phase=new(PairActivityKind.Idle)};
        var initial=changes; slot.LocalReadToken++; slot.LocalReadToken--;
        Check.Require(changes==initial,"An idle local journal read woke status watchers");
        slot.RemoteReadToken++; slot.RemoteReadToken--;
        slot.Wait=new(PairActivityKind.WaitForDropbox); slot.Wait=null;
        Check.Require(changes==initial+4,"A coarse-idle scan or slowdown did not wake status watchers");
        slot.Phase=new(PairActivityKind.Compare); var comparing=changes;
        slot.Phase=new(PairActivityKind.Apply);
        using var upload=slot.Enter(new(PairActivityKind.Upload)); upload.Update(3,false);
        Check.Require(changes==comparing,"Detailed work must not trigger a full status read per item or byte");
    }

    private static void CheckWire(PairInfo pair, PairActivityInfo expected, string expectedJson)
    {
        using var wire = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(pair, ApiWire.Json));
        using var fixture = JsonDocument.Parse(expectedJson);
        var actual = wire.RootElement.GetProperty("activity");
        foreach (var field in fixture.RootElement.EnumerateObject())
            Check.Require(actual.GetProperty(field.Name).GetRawText() == field.Value.GetRawText(), "Unexpected wire value: " + field.Name);
        Check.Require(wire.RootElement.Deserialize<PairInfo>(ApiExchange.Reply)?.Activity == expected,
            "Activity must round-trip through the existing API reply options");
    }
}

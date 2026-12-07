using System.Text.Json;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Host;

internal static class PairActivityContractChecks
{
    internal static Task Run()
    {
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

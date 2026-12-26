using System.Net;
using System.Net.Http;
using System.Text.Json;
using SyncShark.Android.Update;
using SyncShark.Cli.Shared;

namespace SyncShark.Android.Tests;

internal sealed class AndroidReleaseFeedTests : HttpMessageHandler
{
    private const string Tags = "git/matching-refs/tags/android-v";
    private const string Releases = "releases/tags/android-v";
    private const string Api = "https://api.github.com/repos/massdex/sync-shark-releases/";
    private const string Name = "SyncShark-Android-v0.10.0.apk";
    private const string Asset = "https://github.com/massdex/sync-shark-releases/releases/download/android-v0.10.0/" + Name;
    private static readonly string Digest = "sha256:" + new string('a', 64);
    private readonly List<string> paths = [];
    internal string Fault = "";
    internal TaskCompletionSource? Hold;
    internal int Count => paths.Count;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsoluteUri;
        paths.Add(path);
        if (Hold != null) await Hold.Task.WaitAsync(token);
        // The failure of the app's own connection, not an invented one: no name ending in .invalid ever resolves (RFC 6761).
        if (Fault == "offline")
            using (await StageLimit.Run("a name that never resolves", limit => AndroidReleaseFeed.Default.Read("https://offline.invalid/", limit))) { }
        if (path == Api + Tags)
        {
            var tags = new[] { "v99.0.0", "android-v0.9.9", "android-v1.0.0-rc1", "android-v0.10.0", "android-v01.2.3", "android-v9.1" };
            return Response(tags.Select(tag => new { @ref = "refs/tags/" + tag }));
        }
        if (Fault == "missing") return new HttpResponseMessage(HttpStatusCode.NotFound);
        var version = path == Api + Releases + "0.9.0" ? "0.9.0" : "0.10.0";
        Check.Require(path == Api + Releases + version, path);
        var file = new {
            name = Fault == "name" ? "wrong.apk" : Name.Replace("0.10.0", version),
            browser_download_url = Fault == "url" ? Asset + "?wrong" : Asset.Replace("0.10.0", version),
            size = Fault == "size" ? 0 : 10,
            digest = Fault switch { "null" => null, "digest" => Digest[..^1], "bad" => Digest.Replace('a', 'z'), _ => Digest }
        };
        return Response(new {
            tag_name = Fault == "tag" ? "v0.10.0" : "android-v" + version,
            draft = Fault == "draft", prerelease = Fault == "preview", body = Fault == "notes" ? null : version,
            assets = Enumerable.Repeat(file, Fault switch { "duplicate" => 2, "absent" => 0, _ => 1 })
        });
    }

    private static HttpResponseMessage Response(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

    internal static async Task Run()
    {
        Check.Require(ReleaseMetadata.ReleaseApi.AbsoluteUri == Api && Asset.StartsWith(ReleaseMetadata.ReleaseSite.AbsoluteUri, StringComparison.Ordinal) &&
            AndroidReleaseFeed.Releases == ReleaseMetadata.ReleaseSite.AbsoluteUri + "releases", "The phone and Windows share one release address");
        using var handler = new AndroidReleaseFeedTests();
        using var client = new HttpClient(handler);
        var feed = new AndroidReleaseFeed(client);
        var latest = await feed.Latest(() => { }, default);
        Check.Require(latest.Version == new Version(0, 10, 0) && latest.Url == Asset && latest.Size == 10 &&
            handler.paths.SequenceEqual(new[] { Api + Tags, Api + Releases + "0.10.0" }), "Numeric tag choice independent of Windows latest");
        Check.Require(await feed.Notes(latest.Version, latest, default) == "0.10.0" && handler.Count == 2, "Reuse installed notes");
        var installed = new Version(0, 9, 0);
        Check.Require(await feed.Notes(installed, latest, default) == "0.9.0" && handler.Count == 3, "Read installed tag only");
        handler.Fault = "notes";
        Check.Require(await feed.Notes(installed, latest, default) == null, "Missing notes must not substitute latest");
        foreach (var fault in new[] { "missing", "draft", "preview", "name", "absent", "duplicate", "tag", "size", "url", "null", "digest", "bad" })
        {
            handler.Fault = fault;
            handler.paths.Clear();
            var refused = false;
            try { await feed.Latest(() => { }, default); }
            catch (Exception error) when (UpdateFailure.Explains(error)) { refused = true; }
            Check.Require(refused && handler.paths.SequenceEqual(new[] { Api + Tags, Api + Releases + "0.10.0" }), fault);
        }
    }
}

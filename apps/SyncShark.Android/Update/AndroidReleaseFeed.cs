using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Reads Android tags and their exact GitHub releases, independently of the Windows latest release.</summary>
internal sealed class AndroidReleaseFeed(HttpClient client)
{
    private const string Tag = "android-v";
    private const string Reference = "refs/tags/" + Tag;
    // GitHub REST API: "List matching references" and "Get a release by tag name".
    private const string MatchingTags = "git/matching-refs/tags/" + Tag;
    private const string ReleaseByTag = "releases/tags/" + Tag;
    private const string Agent = "SyncShark-Android"; // GitHub refuses a request without a user agent.
    private const string Algorithm = "sha256:";
    // The handler the sync uses: it reports a lost network as HttpRequestException, where Android's own throws a WebException.
    internal static readonly AndroidReleaseFeed Default = new(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }));
    internal static readonly string Releases = new Uri(ReleaseSite, "releases").AbsoluteUri;
    private static string Name(Version version) => $"SyncShark-Android-v{version}.apk";
    internal static string Url(Version version) => $"{Releases}/download/{Tag}{version}/{Name(version)}";

    internal async Task<JsonDocument> Read(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ReleaseApi, path));
        request.Headers.UserAgent.ParseAdd(Agent);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(body, cancellationToken: token).ConfigureAwait(false);
    }

    internal async Task<AndroidRelease> Latest(Action foundTag, CancellationToken token)
    {
        using var tags = await Read(MatchingTags, token);
        var highest = Answer(tags, Highest);
        foundTag();
        return await Release(highest, token);
    }

    // A reply of another shape is an invalid release, not a fault of the reader.
    private static T Answer<T>(JsonDocument reply, Func<JsonElement, T> read)
    {
        try { return read(reply.RootElement); }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static Version Highest(JsonElement tags)
    {
        Version? highest = null;
        foreach (var tag in tags.EnumerateArray())
        {
            var name = tag.GetProperty("ref").GetString();
            if (name?.StartsWith(Reference, StringComparison.Ordinal) != true) continue;
            Version candidate;
            try { candidate = Stable(name[Reference.Length..]); }
            catch (InvalidDataException) { continue; } // Prefix matching also returns preview tags.
            if (highest == null || candidate > highest) highest = candidate;
        }
        return highest ?? throw Invalid();
    }

    private async Task<AndroidRelease> Release(Version version, CancellationToken token)
    {
        using var document = await Read(ReleaseByTag + version, token);
        return Answer(document, root => Release(version, root));
    }

    private static AndroidRelease Release(Version version, JsonElement root)
    {
        if (root.GetProperty("tag_name").GetString() != Tag + version || root.GetProperty("draft").GetBoolean() ||
            root.GetProperty("prerelease").GetBoolean()) throw Invalid();
        var name = Name(version);
        var asset = root.GetProperty("assets").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        var digest = asset.GetProperty("digest").GetString();
        if (asset.GetProperty("browser_download_url").GetString() != Url(version) ||
            !asset.GetProperty("size").TryGetInt64(out var size) || size <= 0 ||
            digest?.StartsWith(Algorithm, StringComparison.Ordinal) != true ||
            Convert.FromHexString(digest[Algorithm.Length..]).Length != SHA256.HashSizeInBytes) throw Invalid();
        return new(version, size, digest[Algorithm.Length..], root.TryGetProperty("body", out var body) ? body.GetString() : null);
    }

    internal async Task<string?> Notes(Version installed, AndroidRelease? saved, CancellationToken token)
    {
        if (saved?.Version == installed && !string.IsNullOrWhiteSpace(saved.Notes)) return saved.Notes;
        return (await Release(installed, token)).Notes;
    }
}

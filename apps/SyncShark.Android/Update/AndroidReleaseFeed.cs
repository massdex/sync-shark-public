using System;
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
    private const string Repository = "massdex/sync-shark-releases";
    private const string Tag = "android-v";
    private const string Reference = "refs/tags/" + Tag;
    private const string Algorithm = "sha256:";
    private static readonly Uri Api = new UriBuilder(Uri.UriSchemeHttps, "api.github.com") { Path = $"repos/{Repository}/" }.Uri;
    internal static readonly string Releases = new UriBuilder(Uri.UriSchemeHttps, "github.com") { Path = $"{Repository}/releases" }.Uri.AbsoluteUri;
    private static string Name(Version version) => $"SyncShark-Android-v{version}.apk";
    internal static string Url(Version version) => $"{Releases}/download/{Tag}{version}/{Name(version)}";

    private async Task<JsonDocument> Read(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        request.Headers.UserAgent.ParseAdd("SyncShark-Android");
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(body, cancellationToken: token).ConfigureAwait(false);
    }

    internal async Task<AndroidRelease> Latest(Action foundTag, CancellationToken token)
    {
        using var tags = await Read("git/matching-refs/tags/" + Tag, token);
        Version highest = null;
        foreach (var tag in tags.RootElement.EnumerateArray())
        {
            var name = tag.GetProperty("ref").GetString();
            if (name?.StartsWith(Reference, StringComparison.Ordinal) != true) continue;
            Version candidate;
            try { candidate = Stable(name[Reference.Length..]); }
            catch (InvalidDataException) { continue; } // Prefix matching also returns preview tags.
            if (highest == null || candidate > highest) highest = candidate;
        }
        if (highest == null) throw Invalid();
        foundTag();
        return await Release(highest, token);
    }

    private async Task<AndroidRelease> Release(Version version, CancellationToken token)
    {
        using var document = await Read("releases/tags/" + Tag + version, token);
        var root = document.RootElement;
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

    internal async Task<string> Notes(Version installed, AndroidRelease saved, CancellationToken token)
    {
        if (saved?.Version == installed && !string.IsNullOrWhiteSpace(saved.Notes)) return saved.Notes;
        return (await Release(installed, token)).Notes;
    }
}

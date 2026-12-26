using System;
using System.IO;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

/// <summary>Where the releases of every platform are published, and what a valid release version is.</summary>
internal static class ReleaseMetadata
{
    private const string Repository = "massdex/sync-shark-releases";
    /// <summary>The repository in GitHub's REST API.</summary>
    internal static readonly Uri ReleaseApi = new UriBuilder(Uri.UriSchemeHttps, "api.github.com") { Path = $"repos/{Repository}/" }.Uri;
    /// <summary>The repository's public pages and files.</summary>
    internal static readonly Uri ReleaseSite = new UriBuilder(Uri.UriSchemeHttps, "github.com") { Path = $"{Repository}/" }.Uri;
    internal static InvalidDataException Invalid() => new(Text.Get(TextKey.UpdateInvalid));
    internal static bool IsStable(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Version? version) =>
        Version.TryParse(text, out version) && version.Build >= 0 && version.Revision < 0 && version.ToString() == text;
    internal static Version Stable(string? text) => IsStable(text, out var version) ? version : throw Invalid();
}

#nullable enable
using System;
using System.Text.Json.Serialization;

namespace SyncShark.Android.Update;

/// <summary>One selected Android asset. Only its version determines its official download location.</summary>
internal sealed record AndroidRelease(Version Version, long Size, string Digest, string? Notes)
{
    [JsonIgnore] internal string Url => AndroidReleaseFeed.Url(Version);
}

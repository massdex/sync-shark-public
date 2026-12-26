using System;
using System.IO;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

internal static class ReleaseMetadata
{
    internal static InvalidDataException Invalid() => new(Text.Get(TextKey.UpdateInvalid));
    internal static Version Stable(string? text) =>
        Version.TryParse(text, out var v) && v.Build >= 0 && v.Revision < 0 && v.ToString() == text ? v : throw Invalid();
}

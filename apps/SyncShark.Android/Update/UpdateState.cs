#nullable enable
using System;
using System.IO;
using System.Text.Json;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Single no-backup record, replaced after each user or provider transition. Attempt is the time of the last check that got an answer.</summary>
internal sealed record UpdateState(DateTimeOffset? Attempt = null, AndroidRelease? Latest = null, UpdateJob? Job = null)
{
    internal AndroidRelease? Offer(Version installed) => Latest?.Version > installed ? Latest : null;

    internal static UpdateState Read(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            return JsonSerializer.Deserialize<UpdateState>(input) ?? throw Invalid();
        }
        catch (FileNotFoundException) { return new(); }
    }

    internal void Save(string path) => StagedFile.Replace(path, output => JsonSerializer.Serialize(output, this));
}

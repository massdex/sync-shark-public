using System;
using System.IO;
using System.Text.Json;

namespace SyncShark.Android.Update;

/// <summary>Single no-backup record, replaced on the main thread after each user or provider transition.</summary>
internal sealed record UpdateState(DateTimeOffset? Attempt = null, AndroidRelease Latest = null, UpdateJob Job = null)
{
    private const string StagingSuffix = ".writing";
    internal AndroidRelease Offer(Version installed) => Latest?.Version > installed ? Latest : null;

    internal static UpdateState Read(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            return JsonSerializer.Deserialize<UpdateState>(input) ?? throw new InvalidDataException();
        }
        catch (FileNotFoundException) { return new(); }
    }

    internal void Save(string path)
    {
        var stage = path + StagingSuffix;
        using (var output = File.Create(stage))
        {
            JsonSerializer.Serialize(output, this);
            output.Flush(flushToDisk: true);
        }
        File.Move(stage, path, overwrite: true);
    }
}

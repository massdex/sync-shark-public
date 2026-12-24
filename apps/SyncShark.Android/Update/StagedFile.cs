#nullable enable
using System;
using System.IO;

namespace SyncShark.Android.Update;

/// <summary>Replaces a private file whole, so an interrupted write leaves the earlier one.</summary>
internal static class StagedFile
{
    private const string Suffix = ".writing";

    internal static void Replace(string path, Action<Stream> write)
    {
        var stage = path + Suffix;
        using (var output = File.Create(stage))
        {
            write(output);
            output.Flush(flushToDisk: true);
        }
        File.Move(stage, path, overwrite: true);
    }

    internal static void Delete(string path)
    {
        File.Delete(path + Suffix);
        File.Delete(path);
    }
}

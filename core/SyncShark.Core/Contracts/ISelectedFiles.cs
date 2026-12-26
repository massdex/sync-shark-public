namespace SyncShark.Core.Contracts;

/// <summary>What the user picked on this device, outside any pair: folders made in the picker, and files and folders for an upload or a download by hand.
/// The device's <see cref="ILocalFiles"/> implements it where the device can act on such a selection.</summary>
public interface ISelectedFiles
{
    /// <summary>Create a child without replacement and return its identity for rename.</summary>
    LocalFacts CreateChild(string directory, string name);

    /// <summary>Rename the same child without replacing a sibling.</summary>
    void RenameChild(string directory, string oldName, string name, LocalFacts expected);

    /// <summary>The form in which this device reads what was picked, or null for one it does not take. It says nothing about whether the item is there.</summary>
    string? Source(string given) => Path.IsPathFullyQualified(given) ? PathNames.NormalizeLocalPath(given) : null;

    /// <summary>What stands at the <paramref name="source"/> now; null when nothing does. Facts with a negative size mark an item that cannot be read.
    /// Body is null for a folder and for such an item. For a file it is not opened yet: its first read opens it, each opening must find these facts, and
    /// <see cref="LocalReadStream.Release"/> lets go of the file between two reads. The caller owns Body from the return on and disposes it in every
    /// case, also when it never read it and after a cancel. A call that throws leaves nothing to dispose.</summary>
    Task<(LocalFacts Facts, LocalReadStream? Body)?> Read(string source, CancellationToken ct);

    /// <summary>Keeps a folder in place until the result is disposed. Without <paramref name="expected"/> it covers the folder and every folder above it.
    /// With it, it covers this one folder, which must have exactly these facts; otherwise it throws <see cref="ChangedUnderneathException"/>.
    /// Null from a device that cannot hold a folder: it only checks the expected facts, and each file is still checked against its own when it is
    /// opened.</summary>
    IDisposable? Hold(string folder, LocalFacts? expected = null);

    /// <summary>Writes a new file into the directory and returns its full path. <paramref name="fill"/> gets an empty hidden file. It writes the whole
    /// content, flushes it to the disk, leaves the stream open, and throws when the content is not whole. Only what it completed is published, under the
    /// name or the next free one (<see cref="StageNames.PublishFree"/>), and never over an item. After an error or a cancel nothing is published and the
    /// hidden file is deleted, unless another program has changed or replaced it. When the app is stopped in between, its next start deletes whatever
    /// file then has the full path of the hidden one. A name of a download stage is refused before <paramref name="fill"/> runs.</summary>
    Task<string> Export(string directory, string name, Func<FileStream, Task> fill, CancellationToken ct);
}

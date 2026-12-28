using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

/// <summary>The app's own capitals-only rename: the temporary name it passes through, how that is recognised, and the end of one that was cut off.</summary>
internal sealed class CaseRename(EngineSettings settings, ILog? appLog)
{
    /// <summary>The temporary name a capitals-only rename to <paramref name="name"/> passes through, in the same folder. It fits NAME_MAX for
    /// every name that does: a long name gives up its last characters to the ending. The store, not the temporary name, keeps the final one.</summary>
    internal string HopName(string name)
    {
        var room = RelativePaths.AndroidNameBytes - Encoding.UTF8.GetByteCount(settings.CaseRenameSuffix);
        int end = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if ((room -= rune.Utf8SequenceLength) < 0) break;
            end += rune.Utf16SequenceLength;
        }
        return PathNames.CaseRenamePath(name[..end], settings.CaseRenameSuffix);
    }

    /// <summary>Whether the name has the ending of a temporary name; that alone does not make it the app's.</summary>
    private bool IsHopName(string name) => PathNames.CaseHopOf(name, settings.CaseRenameSuffix) != null;

    /// <summary>Gives the app's own cut-off capitals-only rename its final name and returns the name the item now has. When the rename
    /// fails, the item keeps the hop name and is observed under it, so it never counts as deleted.</summary>
    private string FinishRename(PairDef pair, string folder, string name, string final)
    {
        var full = Path.Combine(pair.LocalRoot, folder);
        var from = Path.Combine(full, name);
        try
        {
            LocalWrites.MoveFree(from, Path.Combine(full, final));
            appLog.Result(nameof(FinishRename), nameof(Outcome.Done), PathNames.Child(folder, final), pair.Id);
            return final;
        }
        catch (Exception e) when (e is ChangedUnderneathException or InsufficientSpaceException || LocalErrors.IsManagedIoFailure(e))
        {
            appLog.Result(nameof(FinishRename), e.GetType().Name, PathNames.Child(folder, name), pair.Id, e);
            return Path.Exists(from) ? name : final; // Gone: the running rename finished it first.
        }
    }

    /// <summary>For a walk: the name an item now has. The app's own cut-off capitals-only rename gets its final name; every other item keeps its own.</summary>
    internal async Task<string> Named(IObservedStore store, PairDef pair, string folder, string name, LocalFacts facts, CancellationToken ct) =>
        await OwnRename(store, pair, PathNames.Child(folder, name), facts, ct).ConfigureAwait(false) is { } final ? FinishRename(pair, folder, name, final) : name;

    // The Dropbox spelling when the item at path is the app's own capitals-only rename, stopped at its temporary name with that spelling free;
    // otherwise null, whatever the name ends with. The store tells it from what it holds for the item's number in the same folder: the
    // spelling Dropbox has there gives exactly this temporary name, and the device's own spelling differs from it: with equal spellings there
    // was nothing to rename, and the user gave the item this name. Only names with the ending cost a lookup.
    internal async Task<string?> OwnRename(IObservedStore store, PairDef pair, string path, LocalFacts? facts, CancellationToken ct)
    {
        var name = PathNames.Name(path);
        if (facts is not { Size: >= 0, FileId: not 0 } || !IsHopName(name)) return null;
        var folder = PathNames.Folder(path);
        foreach (var stored in (await store.PathsByLocalIdAsync(pair.Id, [facts.FileId], ct).ConfigureAwait(false))[facts.FileId])
        {
            if (PathNames.Key(PathNames.Folder(stored)) != PathNames.Key(folder)) continue;
            var key = PathNames.Key(stored);
            var row = await store.SubtreeAsync(pair.Id, key, ct).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (row?.Key == key && row is { LocalName: { } local, RemoteName: { } final } && local != final && HopName(final) == name
                && ObservationRecorder.IsGone(pair, folder + final) == true) return final;
        }
        return null;
    }
}

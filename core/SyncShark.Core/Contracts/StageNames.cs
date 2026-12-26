namespace SyncShark.Core.Contracts;

/// <summary>Reserved download names in the pair root. Legacy names have no pair id.</summary>
public static class StageNames
{
    private const string Prefix = ".syncshark-";
    private const string Suffix = ".stage";

    private static string Name(string pairId, string stageId) => $"{Prefix}{pairId}-{stageId}{Suffix}";
    /// <summary>Returns a fresh download path under the pair root.</summary>
    public static string For(PairDef pair) => Path.Combine(pair.LocalRoot, Name(pair.Id, ResourceNames.NewId()));
    /// <summary>Creates a unique staging path for an export in the supplied directory.</summary>
    public static string ForExport(string directory) => Path.Combine(directory, Prefix + ResourceNames.NewId() + Suffix);

    /// <summary>Publishes a finished stage under the name or, while that is taken, under "name (2).ext", "name (3).ext" and so on, and returns the name it
    /// got. <paramref name="publish"/> moves the stage to the name it is given and answers true; it answers false only when an item stands at that name.
    /// Everything else, such as a changed stage or a folder that is gone, it throws, which ends the search.</summary>
    public static string PublishFree(string name, Func<string, bool> publish, CancellationToken ct)
    {
        const string numberedLeaf = "{0} ({1}){2}"; // The extension stays last.
        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        for (int n = 1; ; n = checked(n + 1))
        {
            var leaf = n == 1 ? name : string.Format(System.Globalization.CultureInfo.CurrentCulture, numberedLeaf, stem, n, extension);
            ct.ThrowIfCancellationRequested();
            if (publish(leaf)) return leaf;
        }
    }

    internal static string? Pattern(string pairId) => pairId.Length != 0 && pairId.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? Name(pairId, "*") : null;

    /// <summary>Recognizes reserved names, or only one pair's names when checking ownership.</summary>
    public static bool IsStage(string fileName, string? pairId = null)
    {
        if (!fileName.StartsWith(Prefix, StringComparison.Ordinal) || !fileName.EndsWith(Suffix, StringComparison.Ordinal)) return false;
        var ids = fileName.AsSpan(Prefix.Length, fileName.Length - Prefix.Length - Suffix.Length);
        var split = ids.LastIndexOf('-');
        if (split == 0 || pairId != null && (split < 0 || !ids[..split].SequenceEqual(pairId))) return false;
        var guid = ids[(split + 1)..];
        return guid.Length == ResourceNames.IdLength && Guid.TryParseExact(guid, ResourceNames.IdFormat, out _);
    }

    /// <summary>Recognizes only the names that <see cref="ForExport"/> gives: reserved, and without a pair.</summary>
    public static bool IsExport(string fileName) => IsStage(fileName) && fileName.Length == Prefix.Length + ResourceNames.IdLength + Suffix.Length;
}

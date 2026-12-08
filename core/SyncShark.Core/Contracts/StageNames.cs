namespace SyncShark.Core.Contracts;

/// <summary>Reserved download names in the pair root. Legacy names have no pair id.</summary>
public static class StageNames
{
    private const string Prefix = ".syncshark-";
    private const string Suffix = ".stage";

    private static string Name(string pairId, string stageId) => $"{Prefix}{pairId}-{stageId}{Suffix}";
    /// <summary>Returns a fresh download path under the pair root.</summary>
    public static string For(PairDef pair) => Path.Combine(pair.LocalRoot, Name(pair.Id, ResourceNames.NewId()));
    internal static string Pattern(string pairId) => Name(pairId, "*");

    /// <summary>Recognizes both the legacy and pair-specific reserved names.</summary>
    public static bool IsStage(string fileName)
    {
        if (!fileName.StartsWith(Prefix, StringComparison.Ordinal) || !fileName.EndsWith(Suffix, StringComparison.Ordinal)) return false;
        var ids = fileName.AsSpan(Prefix.Length, fileName.Length - Prefix.Length - Suffix.Length);
        if (ids.Length > ResourceNames.IdLength)
        {
            if (ids[ResourceNames.IdLength] != '-' || !IsId(ids[..ResourceNames.IdLength])) return false;
            ids = ids[(ResourceNames.IdLength + 1)..];
        }
        return IsId(ids);
    }

    internal static bool IsId(ReadOnlySpan<char> value) => value.Length == ResourceNames.IdLength && Guid.TryParseExact(value, ResourceNames.IdFormat, out _);
}

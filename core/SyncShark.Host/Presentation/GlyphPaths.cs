using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>Stroke paths on a 24 by 24 canvas for file families and status badges.</summary>
public static class GlyphPaths
{
    /// <summary>The fallback when the platform has no associated file icon.</summary>
    public static string For(FileGroup group) => Named[group.ToString()];

    /// <summary>The badge drawn over the fin for this state.</summary>
    public static string For(TrayState state) => Named[PairStateMapper.Glyphs[state]];

    internal static readonly IReadOnlyDictionary<string, string> Named = Load();

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var catalog = CliCatalogResource.Load(typeof(CliCatalogResource).Assembly, "SyncShark.GlyphPaths.json");
        return catalog.RootElement.EnumerateObject().ToDictionary(p => p.Name,
            p => p.Value.GetString() ?? throw new InvalidDataException(p.Name), StringComparer.Ordinal);
    }
}

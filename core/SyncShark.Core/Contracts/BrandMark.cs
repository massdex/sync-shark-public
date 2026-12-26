namespace SyncShark.Core.Contracts;

/// <summary>Filled fin and wave outlines on the shared 100 by 100 brand canvas.</summary>
public static class BrandMark
{
    /// <summary>The fin.</summary>
    public static string FinPath { get; }
    /// <summary>The wave under the fin.</summary>
    public static string WavePath { get; }

    static BrandMark()
    {
        using var outlines = EmbeddedJson.Load(typeof(BrandMark).Assembly, ResourceNames.GlyphPaths);
        FinPath = outlines.RootElement.GetProperty(nameof(FinPath)).GetString() ?? throw new InvalidDataException(nameof(FinPath));
        WavePath = outlines.RootElement.GetProperty(nameof(WavePath)).GetString() ?? throw new InvalidDataException(nameof(WavePath));
    }
}

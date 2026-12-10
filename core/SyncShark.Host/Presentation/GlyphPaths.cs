namespace SyncShark.Host.Presentation;

/// <summary>Stroke paths on a 24 by 24 canvas for file families and status badges.</summary>
public static class GlyphPaths
{
    /// <summary>The fallback when the platform has no associated file icon.</summary>
    public static string For(FileGroup group) => Named[group.ToString()];

    /// <summary>The badge drawn over the fin for this state.</summary>
    public static string For(TrayState state) => Named[PairStateMapper.Glyphs[state]];

    internal static readonly IReadOnlyDictionary<string, string> Named = new Dictionary<string, string>
    {
        [nameof(FileGroup.Documents)] = "M5,2 H15 L20,7 V22 H5 Z M8,11 H17 M8,15 H17 M8,19 H14",
        [nameof(FileGroup.Spreadsheets)] = "M3,4 H21 V20 H3 Z M3,9 H21 M3,14 H21 M9,9 V20 M15,9 V20",
        [nameof(FileGroup.Presentations)] = "M2,3 H22 M4,4 V16 H20 V4 M12,16 V20 M8,22 L12,19 16,22",
        [nameof(FileGroup.Pdf)] = "M5,2 H15 L20,7 V22 H5 Z M7,18 Q12,12 12,7 Q12,13 17,16 Q12,14 7,18",
        [nameof(FileGroup.Images)] = "M3,4 H21 V20 H3 Z M4,17 L9,11 13,15 16,12 20,17 M15,8 H16",
        [nameof(FileGroup.Video)] = "M2,5 H16 V19 H2 Z M16,10 L22,6 V18 L16,14",
        [nameof(FileGroup.Audio)] = "M9,17 V5 L20,3 V15 M9,17 A3,3 0 1 1 6,14 H9 M20,15 A3,3 0 1 1 17,12 H20",
        [nameof(FileGroup.Archives)] = "M5,2 H19 V22 H5 Z M11,2 V5 H13 V8 H11 V11 H13 V14 M10,15 H14 V19 H10 Z",
        [nameof(FileGroup.CodeText)] = "M8,6 L2,12 8,18 M16,6 L22,12 16,18 M14,4 L10,20",
        [nameof(FileGroup.Other)] = "M5,2 H14 L20,8 V22 H5 Z M14,2 V8 H20",
        [nameof(FileGroup.Folders)] = "M3,6 H9 L11,8 H21 V20 H3 Z M3,6 V4 H9 L11,6",
        ["check"] = "M4,12 L9,17 20,6",
        ["sync"] = "M3,10 A9,9 0 0 1 19,5 L21,8 M21,2 V8 H15 M21,14 A9,9 0 0 1 5,19 L3,16 M3,22 V16 H9",
        ["history"] = "M3,10 A9,9 0 1 1 4,18 M3,3 V10 H10 M12,7 V12 L16,14",
        ["attention"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,7 V13 M12,17 V18",
        ["pause"] = "M6,4 H9 V20 H6 Z M15,4 H18 V20 H15 Z",
        ["info"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,10 V18 M12,6 V7",
    };
}

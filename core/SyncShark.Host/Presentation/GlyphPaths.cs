using SyncShark.Cli.Shared.Api;
using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>Stroke paths on a 24 by 24 canvas for file families and status badges, plus the Dropbox logo's own brand canvas.</summary>
public static class GlyphPaths
{
    /// <summary>The fallback when the platform has no associated file icon.</summary>
    public static string For(FileGroup group) => Named[group.ToString()];

    /// <summary>The badge drawn over the fin for this state.</summary>
    public static string For(TrayState state) => Named[PairStateMapper.Glyphs[state]];

    /// <summary>The filled Dropbox logo on its original brand canvas.</summary>
    public static string Dropbox => Named["dropbox"];

    /// <summary>The width of the Dropbox logo's original brand canvas.</summary>
    public static double DropboxCanvasWidth => Catalog.Canvas.Width;

    /// <summary>The height of the Dropbox logo's original brand canvas.</summary>
    public static double DropboxCanvasHeight => Catalog.Canvas.Height;

    /// <summary>Stop showing notices for one item.</summary>
    public static string Stop => Named["stop"];
    /// <summary>Hide the current issue.</summary>
    public static string Pause => For(TrayState.Paused);

    /// <summary>The editor save command.</summary>
    public static string Save => Named["save"];

    /// <summary>The editor discard command.</summary>
    public static string Discard => Named["delete"];

    /// <summary>The open-in-full-page command on the standard glyph canvas.</summary>
    public static string External => Named["external"];

    /// <summary>The glyph for a completed change category on Android Home.</summary>
    public static string ForChange(int category) => category switch {
        Cli.Shared.RunHistory.Upload => Named[nameof(ClientKey.FilterUpload)], Cli.Shared.RunHistory.Download => Download,
        Cli.Shared.RunHistory.Deletion => Discard, Cli.Shared.RunHistory.Move => Named[nameof(ClientKey.FilterMove)],
        _ => throw new ArgumentOutOfRangeException(nameof(category)) };

    private static string Download => Named["download"];

    internal static IReadOnlyDictionary<string, string> Named => Catalog.Named;

    private static readonly GlyphCatalog Catalog = Load();

    private sealed record GlyphCatalog(IReadOnlyDictionary<string, string> Named, (double Width, double Height) Canvas);

    private static GlyphCatalog Load()
    {
        using var source = CliCatalogResource.Load(typeof(CliCatalogResource).Assembly, "SyncShark.GlyphPaths.json");
        var named = source.RootElement.EnumerateObject().ToDictionary(p => p.Name,
            p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? throw new InvalidDataException(p.Name)
                : p.Value.GetProperty("path").GetString() ?? throw new InvalidDataException(p.Name),
            StringComparer.Ordinal);
        var dropbox = source.RootElement.GetProperty("dropbox");
        return new(named, (dropbox.GetProperty("width").GetDouble(), dropbox.GetProperty("height").GetDouble()));
    }
}

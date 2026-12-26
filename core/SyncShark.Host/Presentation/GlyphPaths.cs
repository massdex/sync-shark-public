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

    /// <summary>The editor discard command.</summary>
    public static string Discard => Named["delete"];

    /// <summary>The open-in-full-page command on the standard glyph canvas.</summary>
    public static string External => Named["external"];

    /// <summary>The link beside a pair name on Home.</summary>
    public static string Link => Named["link"];

    /// <summary>Change a pair or a folder.</summary>
    public static string Edit => Named["edit"];

    /// <summary>The Dropbox account of a folder.</summary>
    public static string Person => Named["person"];

    /// <summary>Notices, when there is none.</summary>
    public static string Bell => Named["bell"];

    /// <summary>Notices, when there are some; a filled shape.</summary>
    public static string BellFilled => Named["bellFilled"];

    /// <summary>Add one more.</summary>
    public static string Add => Named["add"];

    /// <summary>Close a sheet or take an entry out of a list.</summary>
    public static string Close => Named["close"];

    /// <summary>Copy a text.</summary>
    public static string Copy => Named["copy"];

    /// <summary>Read the folders again.</summary>
    public static string Refresh => Named["refresh"];

    /// <summary>Search.</summary>
    public static string Search => Named["search"];

    /// <summary>The phone's own side.</summary>
    public static string Phone => Named["phone"];

    /// <summary>Take a pair off the list; no file goes.</summary>
    public static string RemovePair => Named["removePair"];

    /// <summary>Create a folder.</summary>
    public static string NewFolder => Named["newFolder"];

    /// <summary>Resume.</summary>
    public static string Play => Named["play"];

    /// <summary>Close what opened in place.</summary>
    public static string Up => Named["up"];

    /// <summary>Open in place.</summary>
    public static string Down => Named["down"];

    /// <summary>More actions.</summary>
    public static string More => Named["more"];

    /// <summary>Filters.</summary>
    public static string Filter => Named["filter"];

    /// <summary>A period, or an item that waits.</summary>
    public static string Clock => Named["clock"];

    /// <summary>One step back.</summary>
    public static string Back => Named["back"];

    /// <summary>One step further.</summary>
    public static string Next => Named["next"];

    /// <summary>The Activity page.</summary>
    public static string Activity => Named["activity"];

    /// <summary>A problem.</summary>
    public static string Attention => For(TrayState.NeedsAttention);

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
        using var source = EmbeddedJson.Load(typeof(EmbeddedJson).Assembly, "SyncShark.GlyphPaths.json");
        var named = source.RootElement.EnumerateObject().ToDictionary(p => p.Name,
            p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? throw new InvalidDataException(p.Name)
                : p.Value.GetProperty("path").GetString() ?? throw new InvalidDataException(p.Name),
            StringComparer.Ordinal);
        var dropbox = source.RootElement.GetProperty("dropbox");
        return new(named, (dropbox.GetProperty("width").GetDouble(), dropbox.GetProperty("height").GetDouble()));
    }
}

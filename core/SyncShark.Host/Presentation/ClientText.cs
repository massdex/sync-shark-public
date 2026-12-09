using System.Globalization;
using System.Reflection;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The one wording table every client renders. Text lives in desktop-strings.json; code and views ask by key,
/// so a wording change never needs a code or view edit (R16).
/// </summary>
public static class ClientText
{
    private const string ResourceName = "SyncShark.DesktopStrings.json";

    // Decimal size units step by 1000 (SI prefixes, BIPM SI Brochure 9th edition, table 7).
    private const decimal SiPrefixStep = 1000;

    /// <summary>Every wording by key.</summary>
    public static IReadOnlyDictionary<string, string> Strings { get; } = Load();

    /// <summary>The wording for one key, or the key itself when it is missing.</summary>
    public static string Get(string key)
    {
        return Strings.TryGetValue(key, out var value) ? value : key;
    }

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
    }

    /// <summary>The wording for one key with its arguments formatted, or null when the table has none.</summary>
    public static string? Find(string key, params object?[] arguments)
    {
        return Strings.ContainsKey(key) ? Format(key, arguments) : null;
    }

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var document = CliCatalogResource.Load(Assembly.GetExecutingAssembly(), ResourceName);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            values[property.Name] = property.Value.GetString() ?? string.Empty;
        }

        return values;
    }

    /// <summary>The name of one side of a pair; <paramref name="localName"/> is the client's word for its own side.</summary>
    public static string SideName(Side? side, string localName) => side==Side.Local?localName:Get("Dropbox");

    /// <summary>A byte count in decimal units.</summary>
    public static string FormatSize(ulong bytes)
    {
        ReadOnlySpan<string> units = ["SizeB", "SizeKB", "SizeMB", "SizeGB", "SizeTB", "SizePB", "SizeEB"];
        decimal size = bytes; int unit = 0;
        while (size >= SiPrefixStep) { size /= SiPrefixStep; unit++; }
        return Format("SizeValue", size, Get(units[unit]));
    }
}

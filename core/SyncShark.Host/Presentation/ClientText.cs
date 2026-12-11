using System.Globalization;
using System.Reflection;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The one wording table every client renders. It combines desktop-strings.json with the engine’s device words; callers ask by key,
/// so a wording change never needs a code or view edit.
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

    /// <summary>The wording for one typed key.</summary>
    public static string Get(ClientKey key) => Strings[key.ToString()];

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
    }

    /// <summary>The wording for one typed key with its arguments formatted.</summary>
    public static string Format(ClientKey key, params object?[] arguments) => string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    /// <summary>The message when a saved preference cannot be read and the default is used; the OS reason stays data.</summary>
    public static string PreferenceUnreadable(string choice, string reason) => Format(ClientKey.PreferenceUnreadable, choice, reason);
    /// <summary>The wording for one key with its arguments formatted, or null when the table has none.</summary>
    public static string? Find(string key, params object?[] arguments)
    {
        return Strings.ContainsKey(key) ? Format(key, arguments) : null;
    }

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var document = CliCatalogResource.Load(Assembly.GetExecutingAssembly(), ResourceName);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(ClientKey.PcNoun)] = DeviceWords.Device,
            [nameof(ClientKey.RecycleBin)] = DeviceWords.Bin,
        };
        foreach (var property in document.RootElement.EnumerateObject())
        {
            // Exact declared names only, as the engine's Text.Load does: a catalog entry without a ClientKey is an error.
            if (!Enum.TryParse<ClientKey>(property.Name, ignoreCase: false, out var key) || !Enum.IsDefined(key) || key.ToString() != property.Name)
                throw new InvalidDataException(property.Name);
            values.Add(property.Name, property.Value.GetString() ?? string.Empty);
        }
        // Every ClientKey must have a catalog entry, so a typed key can never read another key's wording.
        foreach (var key in Enum.GetValues<ClientKey>())
            if (!values.ContainsKey(key.ToString())) throw new InvalidDataException(key.ToString());
        return values;
    }

    /// <summary>The name of one side of a pair; <paramref name="localName"/> is the client's word for its own side.</summary>
    public static string SideName(Side? side, string localName) => side==Side.Local?localName:Get(ClientKey.Dropbox);

    /// <summary>A byte count in decimal units.</summary>
    public static string FormatSize(ulong bytes)
    {
        ReadOnlySpan<ClientKey> units = [ClientKey.SizeB, ClientKey.SizeKB, ClientKey.SizeMB, ClientKey.SizeGB, ClientKey.SizeTB, ClientKey.SizePB, ClientKey.SizeEB];
        decimal size = bytes; int unit = 0;
        while (size >= SiPrefixStep) { size /= SiPrefixStep; unit++; }
        return Format(ClientKey.SizeValue, size, Get(units[unit]));
    }
}

using System.Text.Json;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Loads the fake host's visible wording from its owned data file.</summary>
internal static class FakeStrings
{
    private static readonly IReadOnlyDictionary<string, string> Values = Load();

    internal static string Get(string key)
    {
        return Values.TryGetValue(key, out var value) ? value : key;
    }

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var stream = typeof(FakeStrings).Assembly.GetManifestResourceStream(
            "Massdex.SyncShark.Desktop.Host.Fake.fake-strings.json");
        if (stream is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString() ?? string.Empty,
                StringComparer.Ordinal);
    }
}

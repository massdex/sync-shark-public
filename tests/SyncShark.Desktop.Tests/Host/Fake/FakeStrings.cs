using System.IO;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Loads the fake host's visible wording from its owned data file.</summary>
internal static class FakeStrings
{
    private static readonly IReadOnlyDictionary<string, string> Values = Load();

    internal static string Get(string key) => Values[key];

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var document = global::SyncShark.Core.Contracts.EmbeddedJson.Load(typeof(FakeStrings).Assembly,
            "Massdex.SyncShark.Desktop.Tests.Host.Fake.fake-strings.json");
        return document.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString() ?? throw new InvalidDataException(property.Name),
                StringComparer.Ordinal);
    }
}

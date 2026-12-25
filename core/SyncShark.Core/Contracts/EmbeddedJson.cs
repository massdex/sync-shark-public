using System.Reflection;
using System.Text.Json;

namespace SyncShark.Core.Contracts;

/// <summary>The single loader of embedded JSON data files.</summary>
public static class EmbeddedJson
{
    /// <summary>Parses an embedded JSON resource; a missing resource throws, naming it.</summary>
    public static JsonDocument Load(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(resourceName);
        return JsonDocument.Parse(stream);
    }
}

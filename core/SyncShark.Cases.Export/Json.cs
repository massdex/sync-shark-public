using System.Globalization;
using System.Text.Json.Nodes;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Shared JSON conversion: 64-bit values and times are strings so ArkTS never loses precision.</summary>
internal static class Json
{
    /// <summary>A string, or its exact UTF-16 code units when the value is not valid UTF-16 (a lone surrogate would otherwise be replaced).</summary>
    public static JsonNode? Text(string? value)
    {
        if (value is null) return null;
        if (IsValidUtf16(value)) return JsonValue.Create(value);
        var units = new JsonArray();
        foreach (var unit in value) units.Add(JsonValue.Create((int)unit));
        return new JsonObject { ["utf16_units"] = units };
    }

    private static bool IsValidUtf16(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (char.IsHighSurrogate(value[index]))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1])) return false;
                index++;
            }
            else if (char.IsLowSurrogate(value[index])) return false;
        }
        return true;
    }

    public static JsonNode Ticks(long value) => JsonValue.Create(value.ToString(CultureInfo.InvariantCulture));

    public static JsonNode? Ticks(long? value) => value is null ? null : Ticks(value.Value);

    public static JsonObject Time(DateTimeOffset value) => new() { ["ticks"] = Ticks(value.UtcTicks), ["utc"] = Text(value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)) };

    public static JsonNode? Time(DateTimeOffset? value) => value is null ? null : Time(value.Value);

    public static JsonObject Span(TimeSpan value) => new() { ["ticks"] = Ticks(value.Ticks) };

    public static JsonNode? Span(TimeSpan? value) => value is null ? null : Span(value.Value);

    public static JsonObject? Bytes(byte[]? value) => value is null ? null : new() { ["base64"] = JsonValue.Create(Convert.ToBase64String(value)), ["length"] = Ticks(value.Length) };

    public static JsonArray Strings(IEnumerable<string>? values)
    {
        var array = new JsonArray();
        foreach (var value in values ?? []) array.Add(Text(value));
        return array;
    }

    public static JsonArray Array<T>(IEnumerable<T> items) where T : JsonNode
    {
        var array = new JsonArray();
        foreach (var item in items) array.Add(item);
        return array;
    }
}

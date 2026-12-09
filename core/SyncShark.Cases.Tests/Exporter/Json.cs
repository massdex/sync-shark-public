using System.Globalization;
using System.Text.Json.Nodes;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Shared JSON conversion: 64-bit values and times are strings so ArkTS never loses precision.</summary>
internal static class Json
{
    public static JsonNode? Text(string? value) => value is null ? null : JsonValue.Create(value);

    public static JsonNode Ticks(long value) => JsonValue.Create(value.ToString(CultureInfo.InvariantCulture));

    public static JsonNode? Ticks(long? value) => value is null ? null : Ticks(value.Value);

    public static JsonNode? Flag(bool value) => value ? JsonValue.Create(true) : null;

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
}

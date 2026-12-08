using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Encodes JSON frames and checks the exact fields of actionable input records.</summary>
public static class ApiWire
{
    public const int Version = 1;
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter(null, false) } };
    internal static T Input<T>(JsonElement body) where T : class
    {
        // JsonRequired checks missing properties; reject duplicates and explicit null before binding.
        var supplied = new HashSet<string>(StringComparer.Ordinal);
        if (body.ValueKind != JsonValueKind.Object) throw new JsonException();
        foreach (var p in body.EnumerateObject()) if (!supplied.Add(p.Name)) throw new JsonException(p.Name);
        var input = body.Deserialize<T>(Json) ?? throw new JsonException();
        foreach (var property in Json.GetTypeInfo(typeof(T)).Properties)
            if (property.IsRequired && property.Get!(input) == null) throw new JsonException(property.Name);
        return input;
    }
    internal static byte[] Frame<T>(byte kind, T value) => [kind, ..JsonSerializer.SerializeToUtf8Bytes(value, Json)];
    /// <summary>The result frame of a call; a reply too large for one frame becomes Unrepresentable.</summary>
    internal static byte[] ResultFrame(ApiResult result) {
        var reply = Frame(PipeFrame.Result, result);
        return reply.Length - 1 > PipeFrame.MaximumPayload ? Frame(PipeFrame.Result, new ApiResult(ApiResult.Unrepresentable)) : reply;
    }
    internal static byte[] CallFrame<T>(string method, T input, string? instance) => Frame(PipeFrame.Call, new ApiCall(Version, method, JsonSerializer.SerializeToElement(input, Json), instance));
}

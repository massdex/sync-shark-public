using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using SyncShark.Dropbox;

namespace SyncShark.Cases.Export;

/// <summary>Input→output vectors for the settings record and the Dropbox catalog, route, error and wait parsers.</summary>
internal static class ParserVectors
{
    private static readonly string[] RouteNames =
    [
        "files/delete_batch", "files/create_folder_batch", "files/move_batch_v2", "files/upload_session/finish_batch_v2",
        "files/get_metadata", "files/list_folder", "files/list_folder/continue", "files/list_folder/longpoll",
        "files/upload", "files/download", "files/delete_v2", "files/search_v2", "users/get_space_usage",
        "users/get_current_account", "oauth2/authorize", "oauth2/token", "files/does_not_exist",
    ];

    public static JsonObject Build() => new()
    {
        ["settings"] = Settings(),
        ["routes"] = RoutesVector(),
        ["cli_catalog"] = CliCatalog(),
        ["dropbox_errors"] = Errors(),
        ["provider_wait"] = Waits(),
    };

    // The record itself, so a new setting is exported without a line here. Its clock is not a setting; whole numbers are text, as everywhere in the export.
    private static JsonNode Settings()
    {
        var shape = new DefaultJsonTypeInfoResolver { Modifiers = { type =>
        {
            foreach (var property in type.Properties.ToArray())
                if (property.PropertyType == typeof(TimeProvider)) type.Properties.Remove(property);
                else if (property.PropertyType == typeof(int)) property.NumberHandling = JsonNumberHandling.WriteAsString;
        } } };
        return JsonSerializer.SerializeToNode(SettingsParser.Load(), new JsonSerializerOptions { TypeInfoResolver = shape, Converters = { new JsonStringEnumConverter() } })!;
    }

    private static JsonArray RoutesVector()
    {
        var vectors = new JsonArray();
        foreach (var name in RouteNames)
        {
            var vector = new JsonObject { ["route"] = Json.Text(name) };
            Set(vector, "max_entries", () => Json.Ticks(Routes.MaxEntries(name)));
            Set(vector, "style", () => Json.Text(Routes.StyleOf(name).ToString()));
            Set(vector, "policy", () => Json.Text(Routes.PolicyOf(name).ToString()));
            Set(vector, "special", () => Json.Text(Routes.SpecialOf(name)?.ToString()));
            Set(vector, "no_auth", () => JsonValue.Create(Routes.IsNoAuth(name)));
            Set(vector, "void_arg", () => JsonValue.Create(Routes.VoidArg(name)));
            Set(vector, "endpoint", () => Json.Text(Routes.Endpoint(name).AbsoluteUri));
            Set(vector, "name_of", () => Json.Text(Routes.NameOf(Routes.Endpoint(name))));
            vectors.Add(vector);
        }
        vectors.Add(new JsonObject
        {
            ["limits"] = new JsonObject
            {
                ["content_request_bytes"] = Json.Ticks(Routes.ContentRequestBytes),
                ["relocation_files"] = Json.Ticks(Routes.RelocationFiles),
                ["loopback_http_version"] = Json.Text(Routes.LoopbackHttpVersion),
                ["loopback_response_head"] = Json.Text(Routes.LoopbackResponseHead),
            },
        });
        foreach (var json in new[] { "{\"path\":\"/café\"}", "{\"close\":true}", "{\"path\":\"/a\\\"b/😀\"}", "not json" })
            vectors.Add(new JsonObject { ["arg_header_input"] = Json.Text(json), ["arg_header"] = Try(() => Json.Text(Routes.ArgHeader(json))) });
        return vectors;
    }

    private static JsonArray CliCatalog()
    {
        var methods = CliCatalogResource.Methods(EmbeddedJson.Load(typeof(PathNames).Assembly, ResourceNames.Cli).RootElement);
        return Json.Strings(methods.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
    }

    private static JsonArray Errors()
    {
        var vectors = new JsonArray();
        var cases = new (HttpStatusCode Status, bool Write, string Body)[]
        {
            (HttpStatusCode.Conflict, true, """{"error":{".tag":"path","path":{".tag":"conflict","conflict":{".tag":"file"}}}}"""),
            (HttpStatusCode.Conflict, true, "{}"),
            (HttpStatusCode.Conflict, true, """{"error":{".tag":"path","path":{".tag":"not_found"}}}"""),
            (HttpStatusCode.Conflict, true, """{"error":{".tag":"to","to":{".tag":"conflict","conflict":{".tag":"file_ancestor"}}}}"""),
            (HttpStatusCode.Conflict, true, """{"error":{".tag":"too_many_files"}}"""),
            (HttpStatusCode.TooManyRequests, true, """{"error":{".tag":"too_many_requests","retry_after":5}}"""),
            (HttpStatusCode.TooManyRequests, true, """{"error":{"reason":{".tag":"too_many_write_operations"}}}"""),
            (HttpStatusCode.GatewayTimeout, true, "{}"),
            (HttpStatusCode.GatewayTimeout, false, "{}"),
            (HttpStatusCode.ServiceUnavailable, false, "{}"),
            (HttpStatusCode.Forbidden, true, "{}"),
            (HttpStatusCode.OK, true, "{}"),
        };
        foreach (var (status, write, body) in cases)
        {
            using var document = JsonDocument.Parse(body);
            var result = DropboxErrors.Classify(status, document.RootElement.Clone(), write);
            vectors.Add(new JsonObject
            {
                ["status"] = Json.Ticks((int)status),
                ["write"] = JsonValue.Create(write),
                ["body"] = Json.Text(body),
                ["outcome"] = Json.Text(result.Outcome.ToString()),
                ["error"] = Json.Text(result.Error),
                ["wait"] = Json.Span(result.Wait),
            });
        }
        return vectors;
    }

    private static JsonArray Waits()
    {
        var vectors = new JsonArray();
        var cases = new (TimeSpan? Header, string Body)[]
        {
            (null, "{}"),
            (TimeSpan.FromHours(1), "{}"),
            (null, """{"error":{"retry_after":5}}"""),
            (TimeSpan.FromSeconds(3), """{"error":{"retry_after":5}}"""),
            (TimeSpan.FromSeconds(9), """{"error":{"retry_after":5}}"""),
            (null, """{"error":{"retry_after":-1}}"""),
        };
        foreach (var (header, body) in cases)
        {
            using var document = JsonDocument.Parse(body);
            var wait = DropboxProtocol.ProviderWait(header, document.RootElement.Clone());
            vectors.Add(new JsonObject
            {
                ["retry_after_header"] = Json.Span(header),
                ["body"] = Json.Text(body),
                ["wait"] = Json.Span(wait),
            });
        }
        return vectors;
    }

    private static void Set(JsonObject vector, string key, Func<JsonNode?> run) => vector[key] = Try(run);

    private static JsonNode? Try(Func<JsonNode?> run)
    {
        JsonNode? result = null;
        return Json.Refusal(() => result = run()) is { } refusal ? new JsonObject { ["throws"] = Json.Text(refusal) } : result;
    }
}

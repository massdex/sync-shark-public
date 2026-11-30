using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Data.Sqlite;

namespace SyncShark.Import;

public sealed class OldEncoding
{
    private sealed record LegacyPair(string PairId, string Name, string LocalRoot, string DropboxRoot, string ConnectionId,
        string[] IgnoreRules, LegacyExclusion[] Exclusions, FirstRunPolicy FirstRun, bool Enabled, LegacyRoots? Roots = null);
    private sealed record LegacyExclusion(Side Side, string Path, bool Keep, string? RuleId = null, Side? Origin = null);
    private sealed record LegacyDirectory(ulong VolumeSerialNumber, ulong FileId, ulong? FileIdHigh);
    private sealed record LegacyRemote(string AccountId, string RootNamespaceId, string HomeNamespaceId, string FolderId);
    private sealed record LegacyRoots(string LocalRoot, string DropboxRoot, string ConnectionId, LegacyDirectory Local, LegacyRemote Dropbox);
    private sealed record Flag(string Id, Side Origin, string Tail, Side? Endpoint = null, string? FixedPath = null);

    private static readonly JsonSerializerOptions Stored = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver
    {
        Modifiers = { info =>
        {
            if (info.Kind != JsonTypeInfoKind.Object) return;
            if (info.Type == typeof(LegacyRoots) || info.Type == typeof(LegacyDirectory) || info.Type == typeof(LegacyRemote))
                info.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            var parameters = info.Type.GetConstructors().Single().GetParameters();
            foreach (var property in info.Properties)
                property.IsRequired = parameters.Any(p => p.Name == property.Name && !p.HasDefaultValue);
        } }
    } };

    internal static PairDef Pair(string id, string json, bool done, List<Exclusion> legs)
    {
        using var document = JsonDocument.Parse(json);
        RejectDuplicates(document.RootElement);
        var p = document.RootElement.Deserialize<LegacyPair>(Stored) ?? throw new InvalidDataException();
        if (string.IsNullOrEmpty(id) || p.PairId != id || p.Name is null || p.LocalRoot is null || p.DropboxRoot is null ||
            p.ConnectionId is null || !Enum.IsDefined(p.FirstRun) || p.IgnoreRules is null || p.IgnoreRules.Any(s => s is null) || p.Exclusions is null)
            throw new InvalidDataException();
        foreach (var e in p.Exclusions)
        {
            if (e is null || e.Path is null || !Enum.IsDefined(e.Side) || (e.RuleId != null || e.Origin != null) &&
                (!e.Keep || string.IsNullOrEmpty(e.RuleId) || e.Origin is not { } side || !Enum.IsDefined(side))) throw new InvalidDataException();
            legs.Add(new(e.Side, e.Path));
        }
        RootIds? roots = null;
        if (p.Roots is { } r)
        {
            if (r.Local is null || r.Dropbox is null || r.LocalRoot != p.LocalRoot || r.DropboxRoot != p.DropboxRoot ||
                r.ConnectionId != p.ConnectionId || r.Local.FileIdHigh == null && r.Local.VolumeSerialNumber > uint.MaxValue ||
                string.IsNullOrEmpty(r.Dropbox.AccountId) || string.IsNullOrEmpty(r.Dropbox.RootNamespaceId) ||
                string.IsNullOrEmpty(r.Dropbox.HomeNamespaceId) || string.IsNullOrEmpty(r.Dropbox.FolderId)) throw new InvalidDataException();
            var file = r.Local.FileId.ToString(CultureInfo.InvariantCulture);
            if (r.Local.FileIdHigh is ulong high) file = high.ToString(CultureInfo.InvariantCulture) + ":" + file;
            roots = new(unchecked((long)r.Local.VolumeSerialNumber), file, r.Dropbox.FolderId, r.Dropbox.RootNamespaceId);
        }
        return new(id, p.Name, p.Enabled, p.LocalRoot, p.DropboxRoot, "dropbox", p.ConnectionId,
            new(legs, IgnoreRule.Normalize(p.IgnoreRules.SelectMany(IgnoreRule.Parse).ToArray())), p.FirstRun, done, roots, null);
    }

    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException();
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicates(item);
    }

    internal static void AddKeep(SqliteDataReader r, List<Exclusion> legs)
    {
        var value = r.GetString(3);
        var flag = r.GetString(2) switch
        {
            "text" => new Flag(value, Side.Local, value), // The old text form follows both legs; its identity is not migrated.
            "object" => JsonSerializer.Deserialize<Flag>(value, Stored) ?? throw new InvalidDataException(),
            _ => throw new InvalidDataException()
        };
        if (r.GetString(2) == "object" && string.IsNullOrEmpty(flag.Id) || !Enum.IsDefined(flag.Origin) || flag.Tail is null ||
            flag.Endpoint is { } endpoint && !Enum.IsDefined(endpoint) || flag.FixedPath != null && flag.Endpoint == null) throw new InvalidDataException();
        if (flag.Tail.Length != 0) ValidateInventoryPath(flag.Tail);
        if (flag.FixedPath != null) ValidateInventoryPath(flag.FixedPath);
        Add(Side.Local, r.GetString(0)); Add(Side.Remote, r.GetString(1));
        void Add(Side side, string root)
        {
            if (flag.Endpoint == null || flag.Endpoint == side)
                legs.Add(new(side, flag.FixedPath ?? (flag.Tail.Length == 0 ? root : PathNames.Child(root, flag.Tail))));
        }
    }

    // The legacy inventory grammar also permits names that cannot be transferred to Windows.
    private static void ValidateInventoryPath(string path)
    {
        if (path.Contains('\\') || path.Any(char.IsControl) || path.Split('/').Any(s => s is "" or "." or "..")) throw new InvalidDataException();
    }

    internal static ItemRow Row(SqliteDataReader r)
    {
        var path = r.GetString(0);
        var text = r.GetString(4);
        long? id = long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n != 0 &&
            n.ToString(CultureInfo.InvariantCulture) == text ? n : null;
        var hash = r.GetValue(8) is byte[] bytes ? Convert.ToHexString(bytes).ToLowerInvariant() : r.GetString(8);
        var remote = r.GetString(7);
        return new(PathNames.Key(path), path, PathNames.Name(path), PathNames.Name(r.GetString(1)), null, null,
            new(r.GetInt64(3) != 0, id, r.GetInt64(5), r.GetInt64(6), remote.Length == 0 ? null : remote, null,
                hash.Length == 0 ? null : hash, null, null), 0, null);
    }
}

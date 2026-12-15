using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Decodes the canonical and legacy connection lists without changing membership.</summary>
internal static class ConnectionListFormat
{
    private const int AppendSchemaVersion = 1;
    // Released format: 08a9d06b2, AppendOnlyJsonStore.cs:10-11 (PhysicalMaximumRecords).
    private const int MaximumAppendRecords = 100;
    private const string SetOperation = "set";
    private const string DeleteOperation = "delete";
    private const string RecoveryOperation = "recovery";

    // The predecessor's default typed-read options.
    private static readonly JsonSerializerOptions JsonOptions = new();

    // --- 0.3.95 record shapes, ported so the framework decodes exactly as the predecessor did --------------------

    internal sealed record MutableJsonValue<TValue>(bool Present, TValue? Value);

    internal sealed record SlotRecord(int SchemaVersion, long Generation, MutableJsonValue<DropboxConnectionBinding>? Value, string? PayloadSha256);

    private sealed record AppendRecord<TValue>(int SchemaVersion, string? Operation, TValue? Value,
        string? PayloadSha256, RecoveryState? Recovery);

    private sealed record RecoveryState(string? EvidenceFile, string? OriginalSha256, int ValidPrefixByteLength,
        int BadByteLength, string? BadSha256, string? Outcome);

    internal sealed record ProviderCapabilityFlags(
        bool ContentRead,
        bool ContentWrite,
        bool MetadataRead,
        bool MetadataWrite,
        bool SharingRead,
        bool SharingWrite,
        bool StableObjectIds,
        bool DeltaCursor,
        bool NativeMove,
        bool Revisions,
        bool DeletedItems,
        bool ProgrammaticRewind,
        bool FileRequestsRead = false,
        bool FileRequestsWrite = false,
        bool NativeDocuments = false,
        bool Shortcuts = false,
        bool SharedDrives = false,
        bool ConditionalWrites = true);

    internal sealed record ProviderConnectionRecord(
        string ConnectionId,
        string Provider,
        string AccountId,
        string RootNamespaceId,
        string HomeNamespaceId,
        string DisplayName,
        string Email,
        string AccountType,
        string CredentialReference,
        bool IsActive,
        ProviderCapabilityFlags Capabilities);

    internal sealed record DropboxConnectionBinding(
        string ClientId,
        string AccountId,
        string RootNamespaceId,
        string HomeNamespaceId,
        string ContentAccess,
        IReadOnlyList<string> Scopes,
        string ConnectionId = "",
        string DisplayName = "",
        string Email = "",
        string AccountType = "",
        DateTimeOffset? ConnectedUtc = null,
        DateTimeOffset? LastVerifiedUtc = null,
        string CredentialReference = "",
        IReadOnlyList<ProviderConnectionRecord>? RetainedConnections = null,
        IReadOnlyList<DropboxConnectionBinding>? AdditionalConnections = null);

    private const int SlotSchemaVersion = 1;

    internal static SlotRecord? DecodeSlot(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var record = JsonSerializer.Deserialize<SlotRecord>(bytes, JsonOptions);
            if (record is null || record.SchemaVersion != SlotSchemaVersion || record.Generation <= 0 ||
                record.Value is null || record.PayloadSha256 is null)
                return null;
            if (!HashMatches(record.PayloadSha256, document.RootElement, nameof(record.Value))) return null;
            // An omitted Present defaults to false; Present:true with a null Value is valid and yields no membership.
            return record;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> SelectSlot(SlotRecord? a, SlotRecord? b)
    {
        // A successor exists, so two invalid slots refuse rather than roll back to the append log.
        var selected = a is null || b is not null && b.Generation > a.Generation ? b : a;
        if (selected is null) throw InvalidList();
        return selected.Value is { Present: true, Value: { } binding } ? ProjectBinding(binding) : Array.Empty<string>();
    }

    private sealed record NamedAccount(string id, string displayName);

    internal static void WriteCanonical(Stream output, IReadOnlyDictionary<string, string?> accounts)
    {
        JsonSerializer.Serialize(output, accounts.OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => a.Value == null ? (object)a.Key : new NamedAccount(a.Key, a.Value)));
        output.WriteByte((byte)'\n');
    }

    /// <summary>Decodes the canonical array line, or returns null for input governed by legacy precedence.</summary>
    internal static Dictionary<string,string?>? CanonicalAccounts(byte[] bytes)
    {
        SortedDictionary<string,string?>? accounts = null;
        foreach (var line in TerminatedLines(bytes))
        {
            var trimmed = TrimRecord(line);
            if (trimmed.Length == 0) continue;
            if (accounts != null) throw InvalidList();
            JsonDocument document;
            try { document = JsonDocument.Parse(trimmed); }
            catch (JsonException) { return null; }
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
                if (bytes[^1] != (byte)'\n') throw InvalidList();
                accounts = new(StringComparer.Ordinal);
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) accounts.TryAdd(ValidatedConnectionId(item.GetString()!),null);
                    else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty(nameof(NamedAccount.id), out var id) && id.ValueKind == JsonValueKind.String &&
                        item.TryGetProperty(nameof(NamedAccount.displayName), out var name) && name.ValueKind == JsonValueKind.String && name.GetString() is { } label && !string.IsNullOrWhiteSpace(label))
                        accounts[ValidatedConnectionId(id.GetString()!)] = label;
                    else throw InvalidList();
                }
            }
        }
        return accounts == null ? null : new(accounts,StringComparer.Ordinal);
    }

    /// <summary>The 0.3.95 append log: only a wholly empty record is skipped; the framework decodes each record into the
    /// ported shape and the scan stops at the first undecodable/invalid one, counting only applied records. The valid
    /// prefix selects a winner, which is projected once; a superseded set never projects its own ids.</summary>
    internal static IReadOnlyList<string> AppendSet(byte[] bytes)
    {
        DropboxConnectionBinding? winner = null;
        var records = 0;
        foreach (var line in TerminatedLines(bytes))
        {
            if (line.Length == 0) continue; // the predecessor skips a wholly empty record only
            var trimmed = TrimRecord(line);
            JsonDocument document;
            try { document = JsonDocument.Parse(trimmed); }
            catch (JsonException) { break; }
            using (document)
            {
                if (!TryApplyLegacy(trimmed.Span, document.RootElement, ref winner)) break;
            }
            if (++records > MaximumAppendRecords) throw InvalidList();
        }
        return winner is not null ? ProjectBinding(winner) : Array.Empty<string>();
    }

    private static bool TryApplyLegacy(ReadOnlySpan<byte> bytes, JsonElement record, ref DropboxConnectionBinding? winner)
    {
        AppendRecord<DropboxConnectionBinding>? decoded;
        try { decoded = JsonSerializer.Deserialize<AppendRecord<DropboxConnectionBinding>>(bytes, JsonOptions); }
        catch (JsonException) { return false; }
        if (decoded is null || decoded.SchemaVersion != AppendSchemaVersion || decoded.PayloadSha256 is null ||
            string.IsNullOrEmpty(decoded.Operation))
            return false;
        var kind = decoded.Operation;
        if (kind == DeleteOperation)
        {
            if (!HashMatches(decoded.PayloadSha256, Encoding.UTF8.GetBytes(DeleteOperation))) return false;
            winner = null;
            return true;
        }
        if (kind == RecoveryOperation)
        {
            // The predecessor's recovery operation requires its named evidence file; its typed shape is already decoded.
            if (decoded.Recovery is null || string.IsNullOrWhiteSpace(decoded.Recovery.EvidenceFile)) return false;
            return HashMatches(decoded.PayloadSha256, record, nameof(decoded.Recovery));
        }
        if (kind != SetOperation) return false;
        if (decoded.Value is null) return false;
        if (!HashMatches(decoded.PayloadSha256, record, nameof(decoded.Value))) return false;
        winner = decoded.Value;
        return true;
    }

    private static bool HashMatches(string claimed, JsonElement record, string field) =>
        record.TryGetProperty(field, out var raw) && raw.ValueKind != JsonValueKind.Null &&
        HashMatches(claimed, Encoding.UTF8.GetBytes(raw.GetRawText()));

    private static bool HashMatches(string claimed, byte[] payload)
    {
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(claimed), SHA256.HashData(payload));
        }
        catch (FormatException) { return false; }
    }

    private static ReadOnlyMemory<byte> TrimRecord(ReadOnlyMemory<byte> line) =>
        line.Length > 0 && line.Span[^1] == (byte)'\r' ? line[..^1] : line;

    private static IEnumerable<ReadOnlyMemory<byte>> TerminatedLines(byte[] bytes)
    {
        var start = 0;
        int end;
        while ((end = Array.IndexOf(bytes, (byte)'\n', start)) >= 0)
        {
            yield return bytes.AsMemory(start, end - start);
            start = end + 1;
        }
    }

    /// <summary>Projects the selected winner to ids once: its explicit trimmed id or the predecessor's derived account
    /// id, then the same for each additional connection.</summary>
    private static IReadOnlyList<string> ProjectBinding(DropboxConnectionBinding binding)
    {
        var ids = new List<string>();
        AddBindingId(binding, ids);
        if (binding.AdditionalConnections is { } additional)
            foreach (var connection in additional)
            {
                if (connection is null) throw InvalidList();
                AddBindingId(connection, ids);
            }
        return SortedDistinct(ids);
    }

    private static void AddBindingId(DropboxConnectionBinding binding, List<string> ids)
    {
        if (binding.RetainedConnections?.Any(item => item is null) == true) throw InvalidList();
        if (!string.IsNullOrWhiteSpace(binding.ConnectionId))
        {
            ids.Add(ValidatedConnectionId(binding.ConnectionId.Trim()));
            return;
        }
        if (!string.IsNullOrWhiteSpace(binding.AccountId))
        {
            ids.Add(Connections.CreateConnectionId(binding.AccountId));
            return;
        }
        throw InvalidList();
    }

    internal const string ConnectionPrefix = "connection-";
    internal const int ConnectionHashLength = 24;

    internal static string ValidatedConnectionId(string connectionId)
    {
        if (connectionId is null || !connectionId.StartsWith(ConnectionPrefix, StringComparison.Ordinal) ||
            connectionId.Length != ConnectionPrefix.Length + ConnectionHashLength ||
            connectionId.AsSpan(ConnectionPrefix.Length).ContainsAnyExcept("0123456789abcdef"))
            throw InvalidList();
        return connectionId;
    }

    private static string[] SortedDistinct(List<string> ids) =>
        ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal static InvalidDataException InvalidList() => new(Text.Get(TextKey.RootDropboxIdentityInvalid));
}

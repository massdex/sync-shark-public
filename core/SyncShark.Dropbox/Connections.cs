using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>The Dropbox connection list at <c>&lt;ProductRoot&gt;/state/dropbox-connection.jsonl</c>, as in 0.3.95.
/// It holds connection ids and optional display names; the account's saved root identity lives with each pair, so no credential reference
/// is stored or returned here. One canonical representation covers the whole list: one JSON array line of ids or named connections,
/// including <c>[]</c> for the empty list; a zero-byte, blank-line or append-record JSONL is a 0.3.95 legacy log.
/// The legacy value is decoded by the framework into the ported 0.3.95 record shapes (slots first, otherwise the
/// append log) and only its winner is projected to ids.</summary>
public sealed class Connections
{
    private readonly object membership = new();
    private const string StateFolder = "state";
    private const string FileName = "dropbox-connection.jsonl";
    private const string SlotA = "dropbox-connection-a.json";
    private const string SlotB = "dropbox-connection-b.json";
    private const int SlotSchemaVersion = 1;
    // Released format: 08a9d06b2, AppendOnlyJsonStore.cs:10-11 and DualSlotJsonStore.cs:9.
    private const int LegacyMaximumBytes = 1024 * 1024;
    private const string ConnectionPrefix = "connection-";
    private const int ConnectionHashLength = 24;

    /// <summary>The stable connection id of a Dropbox account: <c>connection-</c> and 24 lowercase hex digits of its
    /// domain-separated account hash, as 0.3.95 created it.</summary>
    public static string CreateConnectionId(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId, nameof(accountId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("dropbox\n" + accountId));
        return ConnectionPrefix + Convert.ToHexString(hash).ToLowerInvariant()[..ConnectionHashLength];
    }

    /// <summary>The product's present connection ids: the canonical array line when present, otherwise the 0.3.95
    /// authoritative value of this root (slots first, then the typed append log). A missing list is empty; a malformed
    /// one refuses.</summary>
    public IReadOnlyList<string> Read(string productRoot) => ReadAccounts(productRoot).Keys.ToArray();

    /// <summary>Reads the connected IDs and their saved Dropbox display names, if known.</summary>
    public IReadOnlyDictionary<string,string?> ReadAccounts(string productRoot) { lock (membership) return Resolve(productRoot); }

    /// <summary>Fill a missing label without restoring a connection removed during the account lookup.</summary>
    public void RememberName(string root,string id,string name) {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (membership) {
            var accounts = Resolve(root);
            if (!accounts.TryGetValue(id,out var saved) || saved != null) return;
            accounts[id]=name;
            Publish(FilePath(root),accounts);
        }
    }

    /// <summary>Publish one membership change from the current authority; only a successful save switches reads to the fixed root.</summary>
    public void SetConnected(string productRoot, ref string readRoot, string connectionId, bool connected,string? displayName = null)
    {
        _ = CredentialStore.AccountTarget(connectionId);
        lock (membership)
        {
            var accounts = Resolve(readRoot);
            if (connected) accounts[connectionId] = string.IsNullOrWhiteSpace(displayName) ? accounts.GetValueOrDefault(connectionId) : displayName;
            else accounts.Remove(connectionId);
            Publish(FilePath(productRoot),accounts);
            Volatile.Write(ref readRoot, productRoot);
        }
    }

    /// <summary>Replaces the product's list atomically with its one canonical array line.</summary>
    public void Save(string productRoot, IReadOnlyList<string> connections)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productRoot, nameof(productRoot));
        ArgumentNullException.ThrowIfNull(connections, nameof(connections));
        var ids = connections.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var id in ids) _ = CredentialStore.AccountTarget(id);
        lock (membership) {
            var saved = Resolve(productRoot);
            Publish(FilePath(productRoot), ids.ToDictionary(id=>id,id=>saved.GetValueOrDefault(id)));
        }
    }

    private static string FilePath(string productRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productRoot, nameof(productRoot));
        return Path.Combine(productRoot, StateFolder, FileName);
    }

    private static string StagePath(string target) =>
        // A fresh stage id (the established 32-hex id form) keeps an abandoned same-second stage from blocking a retry.
        target + "." + ResourceNames.NewId() + ".new";

    private static void Publish(string target, IReadOnlyDictionary<string,string?> accounts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var stage = StagePath(target);
        var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                JsonSerializer.Serialize(output, accounts.OrderBy(a=>a.Key,StringComparer.Ordinal)
                    .Select(a=>a.Value == null ? (object)a.Key : new {id=a.Key,displayName=a.Value}));
                output.WriteByte((byte)'\n');
                output.Flush(true);
            }
            File.Move(stage, target, true);
        }
        catch { TryDelete(stage); throw; }
    }

    private static Dictionary<string,string?> Resolve(string productRoot)
    {
        byte[]? bytes;
        try { bytes = File.ReadAllBytes(FilePath(productRoot)); }
        catch (FileNotFoundException) { bytes = null; }
        catch (DirectoryNotFoundException) { bytes = null; }
        if (bytes != null && ConnectionListFormat.ListForm(bytes) == ConnectionListFormat.ListShape.Canonical)
            return ConnectionListFormat.CanonicalAccounts(bytes);
        var ids = SlotsExist(productRoot) ? SlotSet(productRoot) : bytes == null ? [] :
            bytes.Length > LegacyMaximumBytes ? throw ConnectionListFormat.InvalidList() : ConnectionListFormat.AppendSet(bytes);
        return ids.ToDictionary(id=>id,_=>(string?)null,StringComparer.Ordinal);
    }

    private static bool SlotsExist(string productRoot)
    {
        var state = Path.Combine(productRoot, StateFolder);
        return File.Exists(Path.Combine(state, SlotA)) || File.Exists(Path.Combine(state, SlotB));
    }

    private static IReadOnlyList<string> SlotSet(string productRoot)
    {
        var state = Path.Combine(productRoot, StateFolder);
        var a = ReadSlot(Path.Combine(state, SlotA));
        var b = ReadSlot(Path.Combine(state, SlotB));
        // A successor exists, so the legacy log is never consulted; both invalid refuses rather than roll back.
        var selected = SelectSlot(a, b) ?? throw new InvalidDataException(Text.Get(TextKey.RootDropboxIdentityInvalid));
        return selected.Present && selected.Value is not null ? ConnectionListFormat.ProjectBinding(selected.Value) : Array.Empty<string>();
    }

    private sealed record Slot(bool Valid, long Generation, bool Present, ConnectionListFormat.DropboxConnectionBinding? Value);

    private static Slot ReadSlot(string path)
    {
        var invalid = new Slot(false, 0, false, null);
        if (!File.Exists(path)) return invalid;
        if (new FileInfo(path).Length is 0 or > LegacyMaximumBytes) return invalid;
        var bytes = File.ReadAllBytes(path);
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (!root.TryGetProperty("Value", out var rawValue) || rawValue.ValueKind == JsonValueKind.Null)
                return invalid;
            var record = JsonSerializer.Deserialize<ConnectionListFormat.SlotRecord<ConnectionListFormat.MutableJsonValue<ConnectionListFormat.DropboxConnectionBinding>>>(bytes, ConnectionListFormat.JsonOptions);
            if (record is null || record.SchemaVersion != SlotSchemaVersion || record.Generation <= 0 ||
                record.Value is null || record.PayloadSha256 is null)
                return invalid;
            if (!ConnectionListFormat.HashMatches(record.PayloadSha256, Encoding.UTF8.GetBytes(rawValue.GetRawText()))) return invalid;
            // An omitted Present defaults to false; Present:true with a null Value is valid and yields no membership.
            return new Slot(true, record.Generation, record.Value.Present, record.Value.Value);
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or ArgumentException)
        {
            return invalid;
        }
    }

    private static Slot? SelectSlot(Slot a, Slot b)
    {
        if (a.Valid && b.Valid) return a.Generation >= b.Generation ? a : b;
        if (a.Valid) return a;
        if (b.Valid) return b;
        return null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static class ConnectionListFormat
    {
        private const int AppendSchemaVersion = 1;
        // Released format: 08a9d06b2, AppendOnlyJsonStore.cs:10-11 (PhysicalMaximumRecords).
        private const int MaximumAppendRecords = 100;
        private const string SetOperation = "set";
        private const string DeleteOperation = "delete";
        private const string RecoveryOperation = "recovery";

        // The predecessor's default typed-read options.
        internal static readonly JsonSerializerOptions JsonOptions = new();

        // --- 0.3.95 record shapes, ported so the framework decodes exactly as the predecessor did --------------------

        internal sealed record MutableJsonValue<TValue>(bool Present, TValue? Value);

        internal sealed record SlotRecord<TValue>(int SchemaVersion, long Generation, TValue? Value, string? PayloadSha256);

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

        internal enum ListShape { Canonical, Append }

        internal static ListShape ListForm(byte[] bytes)
        {
            // Only one JSON array line is canonical; legacy input (append records, a blank or zero-byte log) is not.
            foreach (var line in TerminatedLines(bytes))
            {
                var trimmed = TrimRecord(line);
                if (trimmed.Length == 0) continue;
                try
                {
                    using var document = JsonDocument.Parse(trimmed);
                    return document.RootElement.ValueKind == JsonValueKind.Array ? ListShape.Canonical : ListShape.Append;
                }
                catch (JsonException) { return ListShape.Append; }
            }
            return ListShape.Append;
        }

        /// <summary>Our canonical list: exactly one JSON array line of ids or named connections; a partial tail or any other value refuses.</summary>
        internal static Dictionary<string,string?> CanonicalAccounts(byte[] bytes)
        {
            if (bytes.Length > 0 && bytes[^1] != (byte)'\n') throw InvalidList();
            var accounts = new SortedDictionary<string,string?>(StringComparer.Ordinal);
            var arrays = 0;
            foreach (var line in TerminatedLines(bytes))
            {
                var trimmed = TrimRecord(line);
                if (trimmed.Length == 0) continue;
                if (++arrays > 1) throw InvalidList();
                JsonDocument document;
                try { document = JsonDocument.Parse(trimmed); }
                catch (JsonException) { throw InvalidList(); }
                using (document)
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Array) throw InvalidList();
                    foreach (var item in document.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String) accounts.TryAdd(ValidatedConnectionId(item.GetString()!),null);
                        else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id",out var id) && id.ValueKind == JsonValueKind.String &&
                            item.TryGetProperty("displayName",out var name) && name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString()))
                            accounts[ValidatedConnectionId(id.GetString()!)]=name.GetString();
                        else throw InvalidList();
                    }
                }
            }
            if (arrays != 1) throw InvalidList();
            return new(accounts,StringComparer.Ordinal);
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
                if (!record.TryGetProperty("Recovery", out var rawRecovery) || rawRecovery.ValueKind == JsonValueKind.Null)
                    return false;
                return HashMatches(decoded.PayloadSha256, Encoding.UTF8.GetBytes(rawRecovery.GetRawText()));
            }
            if (kind != SetOperation) return false;
            if (decoded.Value is null) return false;
            if (!record.TryGetProperty("Value", out var rawValue) || rawValue.ValueKind == JsonValueKind.Null) return false;
            if (!HashMatches(decoded.PayloadSha256, Encoding.UTF8.GetBytes(rawValue.GetRawText()))) return false;
            winner = decoded.Value;
            return true;
        }

        internal static bool HashMatches(string claimed, byte[] payload)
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
        internal static IReadOnlyList<string> ProjectBinding(DropboxConnectionBinding binding)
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

        private static string ValidatedConnectionId(string id)
        {
            _ = CredentialStore.AccountTarget(id);
            return id;
        }

        private static string[] SortedDistinct(List<string> ids) =>
            ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        internal static InvalidDataException InvalidList() => new(Text.Get(TextKey.RootDropboxIdentityInvalid));
    }
}

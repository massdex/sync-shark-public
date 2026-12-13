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
    /// <summary>The stable connection id of a Dropbox account: <c>connection-</c> and 24 lowercase hex digits of its
    /// domain-separated account hash, as 0.3.95 created it.</summary>
    public static string CreateConnectionId(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId, nameof(accountId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("dropbox\n" + accountId));
        return ConnectionListFormat.ConnectionPrefix + Convert.ToHexString(hash).ToLowerInvariant()[..ConnectionListFormat.ConnectionHashLength];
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
        try {
            using var input = File.OpenRead(FilePath(productRoot));
            if (input.Length > LegacyMaximumBytes) {
                // Only an array can outrank the legacy slots. Reject oversized append logs before allocating them.
                int first;
                do { first = input.ReadByte(); } while (first is ' ' or '\t' or '\r' or '\n');
                if (first != '[') return SlotsExist(productRoot) ? SlotSet(productRoot).ToDictionary(id=>id,_=>(string?)null,StringComparer.Ordinal) : throw ConnectionListFormat.InvalidList();
                input.Position = 0;
            }
            bytes = new byte[checked((int)input.Length)]; input.ReadExactly(bytes);
        }
        catch (FileNotFoundException) { bytes = null; }
        catch (DirectoryNotFoundException) { bytes = null; }
        if (bytes != null && ConnectionListFormat.CanonicalAccounts(bytes) is {} accounts)
            return accounts;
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
}

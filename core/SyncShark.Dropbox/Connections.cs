using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>The connection list at
/// <c>&lt;ProductRoot&gt;/state/dropbox-connection.jsonl</c>, as in 0.3.95. It holds connection ids
/// and optional display names; the account's saved root identity lives with each pair, so no
/// credential reference is stored or returned here. One canonical representation covers the whole
/// list: one JSON array line of ids or named connections, including <c>[]</c> for the empty list; a
/// zero-byte, blank-line or append-record JSONL is a 0.3.95 legacy log. The legacy value is decoded
/// by the framework into the ported 0.3.95 record shapes (slots first, otherwise the append log)
/// and only its winner is projected to ids.</summary>
public sealed class Connections
{
    private readonly object membership = new();
    private const string StateFolder = "state";
    private const string FileName = "dropbox-connection.jsonl";
    private const string SlotA = "dropbox-connection-a.json";
    private const string SlotB = "dropbox-connection-b.json";
    // Released format: 08a9d06b2, AppendOnlyJsonStore.cs:10-11 and DualSlotJsonStore.cs:9.
    private const int LegacyMaximumBytes = 1024 * 1024;
    internal const string ConnectionPrefix = "connection-";
    internal const int ConnectionHashLength = 24;

    /// <summary>The Google Drive service key used by the host and the account registry.</summary>
    public const string GoogleService = "google-drive";
    internal const string GooglePrefix = GoogleService + "-";

    private static bool Matches(string? id, string prefix) => id != null &&
        id.Length == prefix.Length + ConnectionHashLength && id.StartsWith(prefix, StringComparison.Ordinal) &&
        !id.AsSpan(prefix.Length).ContainsAnyExcept("0123456789abcdef");

    /// <summary>Whether this is a complete Google account ID, not just a service prefix.</summary>
    public static bool IsGoogle(string? id) => Matches(id, GooglePrefix);

    // Released slots, append records and Dropbox vault targets accept Dropbox IDs only.
    internal static string ValidatedConnectionId(string connectionId) =>
        Matches(connectionId, ConnectionPrefix) ? connectionId : throw ConnectionListFormat.InvalidList();

    private static string AccountId(string id) => IsGoogle(id) ? id : ValidatedConnectionId(id);

    /// <summary>The stable Dropbox ID: connection- and 24 lowercase hex digits, unchanged since 0.3.95.</summary>
    public static string CreateConnectionId(string accountId) =>
        CreateId(DropboxProtocol.ProviderId, ConnectionPrefix, accountId);

    /// <summary>The stable Google Drive ID derived from the exact authenticated subject.</summary>
    public static string CreateGoogleId(string subject) => CreateId(GoogleService, GooglePrefix, subject);

    private static string CreateId(string service, string prefix, string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId, nameof(accountId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(service + "\n" + accountId));
        return prefix + Convert.ToHexString(hash).ToLowerInvariant()[..ConnectionHashLength];
    }

    /// <summary>The product's present connection ids: the canonical array line when present,
    /// otherwise the 0.3.95 authoritative value of this root (slots first, then the typed append
    /// log). A missing list is empty; a malformed one refuses.</summary>
    public IReadOnlyList<string> Read(string productRoot) =>
        ReadAccounts(productRoot).Keys.ToArray();

    /// <summary>Reads the connected IDs and their saved display names, if known.</summary>
    public IReadOnlyDictionary<string, string?> ReadAccounts(string productRoot)
    {
        lock (membership)
            return Resolve(productRoot);
    }

    /// <summary>Fill a missing label without restoring a connection removed during the account
    /// lookup.</summary>
    public void RememberName(string root, string id, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        lock (membership)
        {
            var accounts = Resolve(root);
            if (!accounts.TryGetValue(id, out var saved) || saved != null)
                return;
            accounts[id] = name;
            Publish(FilePath(root), accounts);
        }
    }

    /// <summary>Publish one membership change from the current authority; only a successful save
    /// switches reads to the fixed root.</summary>
    public void SetConnected(string productRoot, ref string readRoot, string connectionId,
        bool connected, string? displayName = null)
    {
        _ = AccountId(connectionId);
        lock (membership)
        {
            var accounts = Resolve(readRoot);
            if (connected)
                accounts[connectionId] = string.IsNullOrWhiteSpace(
                    displayName) ? accounts.GetValueOrDefault(connectionId) : displayName;
            else
                accounts.Remove(connectionId);
            Publish(FilePath(productRoot), accounts);
            Volatile.Write(ref readRoot, productRoot);
        }
    }

    private static string FilePath(string productRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productRoot, nameof(productRoot));
        return Path.Combine(productRoot, StateFolder, FileName);
    }

    private static string StagePath(string target) =>
        // A fresh stage id (the established 32-hex id form) keeps an abandoned same-second stage
        // from blocking a retry.
        target + "." + ResourceNames.NewId() + ".new";

    private static void Publish(string target, IReadOnlyDictionary<string, string?> accounts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var stage = StagePath(target);
        var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                WriteCanonical(output, accounts);
                output.Flush(true);
            }
            File.Move(stage, target, true);
        }
        catch
        {
            TryDelete(stage);
            throw;
        }
    }

    private static Dictionary<string, string?> Resolve(string productRoot)
    {
        byte[]? bytes;
        try
        {
            using var input = File.OpenRead(FilePath(productRoot));
            if (input.Length > LegacyMaximumBytes)
            {
                // Only an array can outrank the legacy slots. Reject oversized append logs before
                // allocating them.
                int first;
                do
                {
                    first = input.ReadByte();
                } while (first is ' ' or '\t' or '\r' or '\n');
                if (first != '[')
                    return SlotsExist(productRoot)
                        ? SlotSet(productRoot).ToDictionary(id => id, _ =>
                        (string?)null, StringComparer.Ordinal)
                        : throw ConnectionListFormat.InvalidList();
                input.Position = 0;
            }
            bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
        }
        catch (FileNotFoundException)
        {
            bytes = null;
        }
        catch (DirectoryNotFoundException)
        {
            bytes = null;
        }
        if (bytes != null && CanonicalAccounts(bytes) is { } accounts)
            return accounts;
        var ids = SlotsExist(productRoot) ? SlotSet(productRoot) : bytes == null ? [] :
            bytes.Length > LegacyMaximumBytes ? throw ConnectionListFormat.InvalidList()
                : ConnectionListFormat.AppendSet(bytes);
        return ids.ToDictionary(id => id, _ => (string?)null, StringComparer.Ordinal);
    }

    private sealed record NamedAccount(string id, string displayName);

    private static void WriteCanonical(Stream output,
        IReadOnlyDictionary<string, string?> accounts)
    {
        JsonSerializer.Serialize(output, accounts.OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => a.Value == null ? (object)a.Key : new NamedAccount(a.Key, a.Value)));
        output.WriteByte((byte)'\n');
    }

    /// <summary>Decodes the canonical array line, or returns null for input governed by legacy
    /// precedence.</summary>
    // One function: one scan decides whether the bytes are the canonical line, a legacy log or refused.
    private static Dictionary<string, string?>? CanonicalAccounts(byte[] bytes)
    {
        SortedDictionary<string, string?>? accounts = null;
        foreach (var line in ConnectionListFormat.TerminatedLines(bytes))
        {
            var trimmed = ConnectionListFormat.TrimRecord(line);
            if (trimmed.Length == 0)
                continue;
            if (accounts != null)
                throw ConnectionListFormat.InvalidList();
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(trimmed);
            }
            catch (JsonException)
            {
                return null;
            }
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    return null;
                if (bytes[^1] != (byte)'\n')
                    throw ConnectionListFormat.InvalidList();
                accounts = new(StringComparer.Ordinal);
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        accounts.TryAdd(AccountId(item.GetString()!), null);
                    else if (item.ValueKind == JsonValueKind.Object
                        && item.TryGetProperty(nameof(NamedAccount.id), out var id)
                        && id.ValueKind == JsonValueKind.String &&
                        item.TryGetProperty(nameof(NamedAccount.displayName), out var name)
                            && name.ValueKind == JsonValueKind.String
                            && name.GetString() is { } label && !string.IsNullOrWhiteSpace(label))
                        accounts[AccountId(id.GetString()!)] = label;
                    else
                        throw ConnectionListFormat.InvalidList();
                }
            }
        }
        return accounts == null ? null : new(accounts, StringComparer.Ordinal);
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
        return ConnectionListFormat.SelectSlot(a, b);
    }

    private static ConnectionListFormat.SlotRecord? ReadSlot(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length is 0 or > LegacyMaximumBytes)
            return null;
        return ConnectionListFormat.DecodeSlot(File.ReadAllBytes(path));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

using System.Globalization;
using System.Reflection;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The one wording table every client renders. It combines client-strings.json, on Windows also client-strings-windows.json, with the
/// engine’s device words; callers ask by key, so a wording change never needs a code or view edit.
/// </summary>
public static class ClientText
{
    // Declared before Strings, whose initializer reads it.
    private static readonly string[] Catalogs = [
        "SyncShark.ClientStrings.json",
#if WINDOWS
        "SyncShark.ClientStringsWindows.json",
#endif
    ];

    // Decimal size units step by 1000 (SI prefixes, BIPM SI Brochure 9th edition, table 7).
    private const decimal SiPrefixStep = 1000;

    /// <summary>Every wording by key.</summary>
    public static IReadOnlyDictionary<string, string> Strings { get; } = Load();

    /// <summary>The wording for one key, or the key itself when it is missing.</summary>
    public static string Get(string key) => Strings.TryGetValue(key, out var value) ? WithService(value, ClientKey.Dropbox) : key;

    /// <summary>The wording for one typed key.</summary>
    public static string Get(ClientKey key, ClientKey service = ClientKey.Dropbox) => WithService(Strings[key.ToString()], service);

    // Resolve only the template, never a path or other value the caller inserts into it.
    private static string WithService(string text, ClientKey service) => text.Contains(ServicePlace, StringComparison.Ordinal)
        ? text.Replace(ServicePlace, Strings[service.ToString()], StringComparison.Ordinal) : text;
    private const string ServicePlace = "{Service}";

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
    }

    /// <summary>The wording for one typed key with its arguments formatted.</summary>
    public static string Format(ClientKey key, params object?[] arguments) => string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    /// <summary>The Home notice label, absent for an unknown or non-positive count.</summary>
    public static string? OpenNotices(long? count) => count switch {
        1 => Get(ClientKey.OneOpenNotice), > 1 => Format(ClientKey.OpenNoticeCount,count), _ => null };

    /// <summary>The message when a saved preference cannot be read and the default is used; the OS reason stays data.</summary>
    public static string PreferenceUnreadable(string choice, string reason) => Format(ClientKey.PreferenceUnreadable, choice, reason);
    /// <summary>The wording for one key with its arguments formatted, or null when the table has none.</summary>
    public static string? Find(string key, params object?[] arguments)
    {
        return Strings.ContainsKey(key) ? Format(key, arguments) : null;
    }

    /// <summary>The answer for a pair whose account and folders another pair already has, wherever it is added, moved or restored.</summary>
    public static string AlreadyPaired => Get(ClientKey.AlreadyPaired);

    /// <summary>Why the host is still waiting to start or resume pairs.</summary>
    public static string StorageUnavailable => Get(ClientKey.StorageUnavailable);

    /// <summary>What became of one restored pair or drive, the same in Settings and on the command line.</summary>
    public static string RestoreLine(string name, ApiResult result) => result.Status == ApiResult.Faults.Missing
        ? Format(ClientKey.PairFolderMissing, name)
        : Format(ClientKey.HomeLine, name, result.IsOk() ? Text.Get(TextKey.StagePairAdded)
            : result.ShownReason() ?? Get(ClientKey.ResultUnknown));

    /// <summary>The phone app's choices that a saved copy holds, one line each for the question before a restore.</summary>
    public static IEnumerable<string> PhoneChoices(AppSettings app)
    {
        if (app.MobileData is {} mobile) yield return Line(ClientKey.MobileData, mobile);
        if (app.PinFilesHeader is {} pinned) yield return Line(ClientKey.PinFilesHeader, pinned);
        if (app.MagicCapsule is {} pill) yield return Line(ClientKey.MagicCapsule, pill);

        static string Line(ClientKey choice, bool on) => Format(ClientKey.HomeLine, Get(choice), Get(on ? ClientKey.FixNamesOn : ClientKey.FixNamesOff));
    }

    /// <summary>A drive that a saved copy holds, for the question before a restore.</summary>
    public static string BackupLine(string account, DrivePreference drive) => Format(ClientKey.BackupDrive, account, drive.Letter, drive.Title);

    /// <summary>A pair that a saved copy holds, for the question before a restore.</summary>
    public static string BackupLine(string account, PairDef pair) => Service(pair) == ClientKey.GoogleDrive
        ? Format(ClientKey.BackupDrivePair, pair.Name, pair.LocalRoot, account, Format(ClientKey.DeviceDetail, Get(ClientKey.GoogleDrive), pair.RemoteRootId))
        : Format(ClientKey.BackupPair, pair.Name, pair.LocalRoot, account, pair.RemoteRoot);

    private static IReadOnlyDictionary<string, string> Load()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(ClientKey.LocalDeviceNoun)] = DeviceWords.Device,
            [nameof(ClientKey.LocalRecoveryBin)] = DeviceWords.Bin,
        };
        foreach (var catalog in Catalogs)
        {
            using var document = EmbeddedJson.Load(Assembly.GetExecutingAssembly(), catalog);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                // Exact declared names only, as the engine's Text.Load does: a catalog entry without a ClientKey is an error.
                if (!EnumNames.TryExact<ClientKey>(property.Name, out _))
                    throw new InvalidDataException(property.Name);
                values.Add(property.Name, property.Value.GetString() ?? string.Empty);
            }
        }
        // Every ClientKey must have a catalog entry, so a typed key can never read another key's wording.
        foreach (var key in Enum.GetValues<ClientKey>())
            if (!values.ContainsKey(key.ToString())) throw new InvalidDataException(key.ToString());
        return values;
    }

    /// <summary>The service that a saved pair syncs with, as the key of its name.</summary>
    public static ClientKey Service(PairDef pair) => pair.Provider==CliSyntax.GoogleService?ClientKey.GoogleDrive:ClientKey.Dropbox;

    /// <summary>The name of one side of a pair; <paramref name="localName"/> is the client's word for its own side.</summary>
    public static string SideName(Side? side, string localName, ClientKey service=ClientKey.Dropbox) => side==Side.Local?localName:Get(service);

    /// <summary>A byte count in decimal units.</summary>
    public static string FormatSize(ulong bytes)
    {
        ReadOnlySpan<ClientKey> units = [ClientKey.SizeB, ClientKey.SizeKB, ClientKey.SizeMB, ClientKey.SizeGB, ClientKey.SizeTB, ClientKey.SizePB, ClientKey.SizeEB];
        decimal size = bytes; int unit = 0;
        while (size >= SiPrefixStep) { size /= SiPrefixStep; unit++; }
        return Format(ClientKey.SizeValue, size, Get(units[unit]));
    }

#if WINDOWS
    /// <summary>The question before a change that needs online-only files on this PC: each pair with its number of files and their size.</summary>
    public static string DownloadQuestion(IEnumerable<(string Pair, long Files, long Bytes)> pairs) =>
        string.Join(Environment.NewLine, pairs.Select(p => p.Files == 1
            ? Format(ClientKey.OnlineOnlyDownloadOne, p.Pair, FormatSize((ulong)p.Bytes))
            : Format(ClientKey.OnlineOnlyDownloadMany, p.Pair, p.Files, FormatSize((ulong)p.Bytes)))
            .Prepend(Get(ClientKey.OnlineOnlyDownload)).Append(Get(ClientKey.OnlineOnlyDownloadAfter)));

#endif
    /// <summary>An account's used and total space in a client's own template. One missing number reads as unavailable; without both, the whole text does.</summary>
    public static string FormatSpace(ClientKey template, ulong? used, ulong? total)
    {
        if (used == null && total == null) return Get(ClientKey.Unavailable);
        return Format(template, Bytes(used), Bytes(total));

        static string Bytes(ulong? value) => value is {} bytes ? FormatSize(bytes) : Get(ClientKey.Unavailable);
    }
}

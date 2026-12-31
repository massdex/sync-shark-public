using System.Text.Json;

namespace SyncShark.Core.Contracts;

/// <summary>Loads the embedded settings once at a composition root; there is no writable overlay.</summary>
public static class SettingsParser
{
    // USN_RECORD_V2 has a 60-byte header and at most 255 UTF-16 units, aligned to 8 bytes after the next-USN field.
    internal const int MinimumJournalPageBytes = sizeof(ulong) + (60 + 255 * sizeof(char) + sizeof(ulong) - 1) / sizeof(ulong) * sizeof(ulong);

    /// <summary>Reads and validates every setting; a missing or invalid one throws, naming it.</summary>
    public static EngineSettings Load()
    {
        using var doc = EmbeddedJson.Load(typeof(EngineSettings).Assembly, ResourceNames.Settings);
        var root = doc.RootElement;
        return ReadInitProperties(root, ReadRecord(root));
    }

    private static InvalidDataException Bad(string name) => new(Text.Get(TextKey.SettingsDefaultsInvalid,(TextArg.Name,name)));
    private static JsonElement Get(JsonElement root, string name) =>
        root.ValueKind==JsonValueKind.Object && root.TryGetProperty(name,out var value) ? value : throw Bad(name);
    private static string ReadString(JsonElement root, string name) =>
        Get(root,name) is { ValueKind:JsonValueKind.String } v ? v.GetString()! : throw Bad(name);
    private static T ReadEnum<T>(JsonElement root, string name) where T:struct,Enum =>
        EnumNames.TryExact<T>(ReadString(root,name),out var value) ? value : throw Bad(name);
    private static int ReadInt(JsonElement root, string name) => Get(root,name) is { ValueKind:JsonValueKind.Number } v && v.TryGetInt32(out var n) && n>0 &&
        (name!=nameof(EngineSettings.JournalPageBufferBytes) || n>=MinimumJournalPageBytes) ? n : throw Bad(name);
    // Symmetric jitter is a fraction of the nominal delay: above 100%, RetryDelay can become negative.
    private static double ReadDouble(JsonElement root, string name) => Get(root,name) is { ValueKind:JsonValueKind.Number } v && v.TryGetDouble(out var n) && double.IsFinite(n) && n>=0 &&
        (name!=nameof(EngineSettings.BackoffSettings.BackoffJitter) || n<=1) ? n : throw Bad(name);
    private static string ReadIgnoreRules(JsonElement root, string name) { var rules=ReadString(root,name); IgnoreRule.Normalize(IgnoreRule.Parse(rules)); return rules; }

    private static EngineSettings ReadRecord(JsonElement root) => new(
        ReadString(root,nameof(EngineSettings.CaseRenameSuffix)),
        ReadInt(root,nameof(EngineSettings.LogRetentionDays)),
        ReadEnum<FirstRunPolicy>(root,nameof(EngineSettings.DefaultFirstRunPolicy)),
        ReadInt(root,nameof(EngineSettings.InitialLimiterLevel)),
        ReadIgnoreRules(root,nameof(EngineSettings.DefaultIgnoreRules)),
        ReadInt(root,nameof(EngineSettings.LogBufferCharacters)),
        ReadInt(root,nameof(EngineSettings.StoreBatchRows)));

    private static EngineSettings ReadInitProperties(JsonElement root, EngineSettings settings)
    {
        var backoff = new EngineSettings.BackoffSettings(
            ReadDouble(root,nameof(EngineSettings.BackoffSettings.InitialBackoffSeconds)),
            ReadDouble(root,nameof(EngineSettings.BackoffSettings.BackoffMultiplier)),
            ReadDouble(root,nameof(EngineSettings.BackoffSettings.BackoffJitter)),
            ReadDouble(root,nameof(EngineSettings.BackoffSettings.MaximumBackoffSeconds)));
        if(Math.Max(backoff.InitialBackoffSeconds,backoff.MaximumBackoffSeconds)*(1+backoff.BackoffJitter)>TimeSpan.MaxValue.TotalSeconds)
            throw Bad(nameof(EngineSettings.BackoffSettings.MaximumBackoffSeconds));
        return settings with
        {
            Backoff = backoff,
            DefaultOneSidePolicy = ReadEnum<OneSidePolicy>(root,nameof(EngineSettings.DefaultOneSidePolicy)),
            StoragePageSize = ReadInt(root,nameof(EngineSettings.StoragePageSize)),
            DiagnosticLogMaxBytes = ReadInt(root,nameof(EngineSettings.DiagnosticLogMaxBytes)),
            DiagnosticDiskReserveBytes = ReadInt(root,nameof(EngineSettings.DiagnosticDiskReserveBytes)),
            LogReadBufferBytes = ReadInt(root,nameof(EngineSettings.LogReadBufferBytes)),
            StreamCopyBufferBytes = ReadInt(root,nameof(EngineSettings.StreamCopyBufferBytes)),
            QuietSeconds = ReadInt(root,nameof(EngineSettings.QuietSeconds)),
            JournalPageBufferBytes = ReadInt(root,nameof(EngineSettings.JournalPageBufferBytes)),
            DropboxConnectAllowanceSeconds = ReadInt(root,nameof(EngineSettings.DropboxConnectAllowanceSeconds)),
            HostPipeConnectTimeoutMilliseconds = ReadInt(root,nameof(EngineSettings.HostPipeConnectTimeoutMilliseconds)),
            TokenRefreshMarginMinutes = ReadInt(root,nameof(EngineSettings.TokenRefreshMarginMinutes)),
            RecycleBinTrimDays = ReadInt(root,nameof(EngineSettings.RecycleBinTrimDays)),
            RecycleBinMaxGigabytes = ReadInt(root,nameof(EngineSettings.RecycleBinMaxGigabytes)),
            DeviceHistoryPieceBytes = ReadInt(root,nameof(EngineSettings.DeviceHistoryPieceBytes)),
            DeviceHistorySendMinutes = ReadInt(root,nameof(EngineSettings.DeviceHistorySendMinutes))
        };
    }
}

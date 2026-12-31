using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for host.setSettings: the app settings to change; the host saves them, and a setting left out keeps its saved value.</summary>
public sealed record HostSettings(bool? FixWindowsNames = null,
    ThemeMode? Theme = null,
    StatusIconStyle? StatusIcons = null,
    int? RecycleBinTrimDays = null,
    bool? MobileData = null,
    bool? PinFilesHeader = null,
    bool? MagicCapsule = null,
    string? DeviceName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IgnoreRule[]? Ignores = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IgnoreRule[]? OriginalIgnores = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RecycleBinMaxGigabytes = null);

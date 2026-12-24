using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for host.setSettings: the app settings to change; the host saves them, and a setting left out keeps its saved value.</summary>
public sealed record HostSettings(bool? FixWindowsNames = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThemeMode? Theme = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatusIconStyle? StatusIcons = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RecycleBinTrimDays = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MobileData = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PinFilesHeader = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MagicCapsule = null);

using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Brings another device's activity here and reports each arrival as a <see cref="DeviceActivity"/>, until the call is cancelled.</summary>
/// <param name="Account">The account that holds the activity.</param>
/// <param name="Device">The other device's ID.</param>
/// <param name="Since">The start of the period to bring.</param>
/// <param name="Ask">Whether to ask the device first for what it has not sent, as picking it and Refresh do.</param>
/// <param name="Once">Whether to end after the first listing instead of following.</param>
public sealed record DeviceFollow([property: JsonRequired] string Account, [property: JsonRequired] string Device,
    [property: JsonRequired] DateTime Since, bool Ask = false, bool Once = false);

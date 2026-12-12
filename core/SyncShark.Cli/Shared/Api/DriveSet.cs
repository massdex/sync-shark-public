using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Requests a drive preference for one account; a null preference disables its mount.</summary>
public sealed record DriveSet([property: JsonRequired] string Account,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DrivePreference? Preference=null);

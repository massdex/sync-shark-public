using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared.Api;

public sealed record DriveSet([property: JsonRequired] string Account,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DrivePreference? Preference=null);

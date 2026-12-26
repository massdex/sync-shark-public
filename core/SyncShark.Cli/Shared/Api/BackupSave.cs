using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Saves a copy of the settings at this absolute file path; a taken name gets a number. The reply is the path written.</summary>
public sealed record BackupSave([property: JsonRequired] string Path);

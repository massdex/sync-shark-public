using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared.Api;
public sealed record DriveStateRow(string Account,DrivePreference? Preference,bool Mounted,string? Error,bool? RuntimeReady);

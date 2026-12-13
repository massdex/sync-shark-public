using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared.Api;
/// <summary>Reports an account's requested drive, mount state and runtime availability.</summary>
public sealed record DriveStateRow(string Account,DrivePreference? Preference,bool Mounted,string? Error,bool? RuntimeReady);

namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>
/// How a host start ended, with the host's readable message when it gave one.
/// <see cref="HostStartStatus.Uncertain"/> is distinct from <see cref="HostStartStatus.Failed"/>:
/// it means the request may have started the host but no answer arrived, so it must not be resent.
/// </summary>
public sealed record HostStartResult(HostStartStatus Status, string? Message);

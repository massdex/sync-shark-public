namespace SyncShark.Cli.Shared.Api;
/// <summary>Carries one page of preview bytes over the host connection.</summary>
public sealed record PreviewChunk(byte[] Bytes);

namespace SyncShark.Cli.Shared.Api;
public sealed record PreviewChunk(byte[] Bytes);
public sealed record PreviewResult(string Kind,string? Url=null);

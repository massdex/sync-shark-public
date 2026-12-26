namespace SyncShark.Cases.Tests.Fakes;

// Large crash fixtures write a full copy buffer before the gate; tiny race fixtures keep their one-byte hook.
internal sealed class GatedBody(byte[] bytes, Action paused) : MemoryStream(bytes, false)
{
    private static readonly int CopyBufferBytes = SettingsParser.Load().StreamCopyBufferBytes;
    private bool resumed;
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (Position == 0 && Length != 0)
        {
            int first = Length > CopyBufferBytes ? CopyBufferBytes : 1;
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, first)], ct);
        }
        if (!resumed) { resumed = true; paused(); }
        return base.ReadAsync(buffer, ct);
    }
}

namespace SyncShark.Core.Tests.Fakes;

// Return one byte first so the callback runs while the stage contains a partial payload.
internal sealed class GatedBody(byte[] bytes, Action paused) : MemoryStream(bytes, false)
{
    private bool resumed;
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (Position == 0 && Length != 0) return base.ReadAsync(buffer[..1], ct);
        if (!resumed) { resumed = true; paused(); }
        return base.ReadAsync(buffer, ct);
    }
}

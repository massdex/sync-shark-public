namespace SyncShark.Core.Contracts;

/// <summary>A checked local read stream that names the failing item when a later read fails.
/// The platform's end check runs when a read reaches the end, before the last buffer is released, and throws when
/// the source changed. A proof lasts for one check, which lets go of the file; without one the file stays open, and
/// its end can be read and checked again.</summary>
public sealed class LocalReadStream(Stream inner, Action? verify = null, IDisposable? proof = null) : Stream
{
    private Stream _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    private int Checked(int read, int requested)
    {
        if (verify != null && read == 0 && requested != 0 && _inner != Stream.Null)
        {
            // UploadContent probes EOF before sending the last buffer. A transport sees the known local change as a failed read of this item only.
            try { verify(); }
            catch (ChangedUnderneathException changed) { Failure = changed; throw new IOException(changed.Message, changed); }
            if (proof != null)
            {
                _inner.Dispose();
                _inner = Stream.Null;
            }
        }
        return read;
    }

    /// <summary>The first failure a read or the end check met, or null.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>True while the inner stream can read.</summary>
    public override bool CanRead => _inner.CanRead;
    /// <summary>Seekable only when the inner stream is.</summary>
    public override bool CanSeek => _inner.CanSeek;
    /// <summary>Always false: local reads are read-only.</summary>
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() => _inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    /// <summary>Not supported: local reads are read-only.</summary>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Not supported: local reads are read-only.</summary>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Reads synchronously, naming the item when the later read fails.</summary>
    public override int Read(byte[] buffer, int offset, int count)
    {
        try { return Checked(_inner.Read(buffer, offset, count), count); }
        catch (Exception error) when (LocalErrors.IsFileFailure(error))
        {
            Failure ??= error; throw;
        }
    }

    /// <summary>Reads synchronously, naming the item when the later read fails.</summary>
    public override int Read(Span<byte> buffer)
    {
        try { return Checked(_inner.Read(buffer), buffer.Length); }
        catch (Exception error) when (LocalErrors.IsFileFailure(error))
        {
            Failure ??= error; throw;
        }
    }

    /// <summary>Reads asynchronously, naming the item when the later read fails.</summary>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            return Checked(await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
        }
        catch (Exception error) when (LocalErrors.IsFileFailure(error))
        {
            Failure ??= error; throw;
        }
    }

    /// <summary>Validates the buffer and forwards to the memory overload.</summary>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>Disposes the inner stream.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { proof?.Dispose(); _inner.Dispose(); }
        base.Dispose(disposing);
    }

    /// <summary>Disposes the inner stream.</summary>
    public override ValueTask DisposeAsync() { proof?.Dispose(); return _inner.DisposeAsync(); }
}

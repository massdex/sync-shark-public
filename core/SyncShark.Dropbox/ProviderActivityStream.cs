using System.Buffers;

namespace SyncShark.Dropbox;

// Read, Write and Flush share the pending operations, timers and one disposal gate so each
// operation retires once.
internal sealed partial class ProviderActivityStream : Stream
{
    private readonly Stream inner;
    private readonly TimeSpan readAllowance;
    private readonly TimeSpan writeAllowance;
    private readonly TimeProvider time;
    private readonly int writeBytes;
    private readonly object gate = new();
    private PendingOperation? read;
    private PendingOperation? write;
    private bool disposed;
    private bool faulted;

    internal ProviderActivityStream(Stream inner, TimeSpan readAllowance,
        TimeSpan writeAllowance, TimeProvider time, int writeBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(readAllowance, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(writeAllowance, TimeSpan.Zero);
        this.inner = inner;
        this.readAllowance = readAllowance;
        this.writeAllowance = writeAllowance;
        this.time = time;
        this.writeBytes = writeBytes;
    }

    public override bool CanRead => !disposed && inner.CanRead;
    public override bool CanWrite => !disposed && inner.CanWrite;
    public override bool CanSeek => !disposed && inner.CanSeek;
    public override long Length => inner.Length;
    public override long Position
    {
        get => inner.Position; set => inner.Position = value;
    }
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => inner.SetLength(value);

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }

    public override int Read(Span<byte> buffer)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            int count = Read(rented, 0, buffer.Length);
            rented.AsSpan(0, count).CopyTo(buffer);
            return count;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count,
        CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        PendingOperation operation = BeginOperation(true, cancellationToken);
        try
        {
            int count = await inner.ReadAsync(buffer,
                operation.Cancellation.Token).ConfigureAwait(false);
            CompleteOperation(operation, cancellationToken, false);
            return count;
        }
        catch
        {
            FailOperation(operation, cancellationToken);
            throw;
        }
        finally
        {
            RetireOperation(operation);
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(
            Math.Min(buffer.Length, writeBytes));
        try
        {
            CheckAvailable(CancellationToken.None);
            if (buffer.IsEmpty)
            {
                Write(Array.Empty<byte>(), 0, 0);
            }
            while (!buffer.IsEmpty)
            {
                int count = Math.Min(buffer.Length, writeBytes);
                buffer[..count].CopyTo(rented);
                Write(rented, 0, count);
                buffer = buffer[count..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count,
        CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        CheckAvailable(cancellationToken);
        if (buffer.IsEmpty)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            return;
        }
        while (!buffer.IsEmpty)
        {
            int count = Math.Min(buffer.Length, writeBytes);
            PendingOperation operation = BeginOperation(false, cancellationToken);
            try
            {
                await inner.WriteAsync(buffer[..count],
                    operation.Cancellation.Token).ConfigureAwait(false);
                CompleteOperation(operation, cancellationToken, true);
            }
            catch
            {
                FailOperation(operation, cancellationToken);
                throw;
            }
            finally
            {
                RetireOperation(operation);
            }
            buffer = buffer[count..];
        }
    }

    public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        CheckAvailable(cancellationToken);
        PendingOperation operation = BeginOperation(false, cancellationToken);
        try
        {
            await inner.FlushAsync(operation.Cancellation.Token).ConfigureAwait(false);
            CompleteOperation(operation, cancellationToken, false);
        }
        catch
        {
            FailOperation(operation, cancellationToken);
            throw;
        }
        finally
        {
            RetireOperation(operation);
        }
    }

    private bool Refused(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        return faulted;
    }

    private void CheckAvailable(CancellationToken cancellationToken)
    {
        if (Refused(cancellationToken))
        {
            throw Faulted();
        }
    }

    private static IOException Faulted() =>
        new();

    private bool RetireStream()
    {
        lock (gate)
        {
            if (disposed)
            {
                return false;
            }
            disposed = true;
            foreach (PendingOperation? operation in new[] { read, write })
            {
                if (operation is not null)
                {
                    operation.Active = false;
                    operation.Timer?.Dispose();
                    operation.Cancellation.Cancel();
                }
            }
            return true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing && RetireStream())
            {
                inner.Dispose();
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            if (RetireStream())
            {
                await inner.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            GC.SuppressFinalize(this);
        }
    }
}

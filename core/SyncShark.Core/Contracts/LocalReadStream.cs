using System.ComponentModel;

namespace SyncShark.Core.Contracts;

/// <summary>A checked local read stream that names the failing item when a later read fails.
/// The platform's end check runs when a read reaches the end, before the last buffer is released, and throws when
/// the source changed. A proof lasts for one check, which lets go of the file; without one the file stays open, and
/// its end can be read and checked again.</summary>
public sealed class LocalReadStream : Stream
{
    private readonly long _length;
    private Func<LocalReadStream>? _open;
    private Stream? _inner;
    private Action? _verify;
    private IDisposable? _proof;
    private (string Path, long Changed)? _version;
    private long _position;

    /// <summary>Reads a file that is open already. The version is its path and the time at which the file system itself noted its last change.</summary>
    public LocalReadStream(Stream inner, Action? verify = null, IDisposable? proof = null, (string Path, long Changed)? version = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        (_inner, _verify, _proof, _version) = (inner, verify, proof, version);
    }

    /// <summary>Opens and checks the file at the first read, and again at the first read after a <see cref="Release"/>.
    /// Every opening must find the version of the first one.</summary>
    public LocalReadStream(Func<LocalReadStream> open, long length) => (_open, _length) = (open, length);

    /// <summary>Lets go of the file until the next read. A file with a proof stays open, because the proof covers one opening;
    /// such a file is open in another program and was opened so that every program can go on with it.</summary>
    public void Release()
    {
        if (_open == null || _proof != null || _inner == null) return;
        _position = _inner.Position;
        _inner.Dispose();
        _inner = null;
    }

    private Stream Opened()
    {
        if (_inner != null) return _inner;
        ObjectDisposedException.ThrowIf(_open == null, this);
        try
        {
            var file = _open();
            try
            {
                // A program can write, keep the size and set the old time of writing back.
                if (_version is { } first && file._version != first) throw new ChangedUnderneathException(first.Path);
                if (_position != 0)
                {
                    // A proof says nothing about the bytes read before it. The program that has the file open can have written since then,
                    // and Windows promises the time of a write only when the file is closed.
                    if (file._proof != null) throw new Win32Exception(LocalErrors.SharingViolationHResult & ushort.MaxValue);
                    file.Position = _position;
                }
            }
            catch { file.Dispose(); throw; }
            (_inner, _verify, _proof, _version) = (file._inner, file._verify, file._proof, file._version);
            return _inner!;
        }
        catch (Exception error)
        {
            Failure ??= error;
            throw new IOException(error.Message, error);
        }
    }

    private int Checked(int read, int requested)
    {
        if (_verify != null && read == 0 && requested != 0 && _inner != Stream.Null)
        {
            // UploadContent probes EOF before sending the last buffer. A transport sees the known local change as a failed read of this item only.
            try { _verify(); }
            catch (ChangedUnderneathException changed) { Failure = changed; throw new IOException(changed.Message, changed); }
            if (_proof != null)
            {
                _inner!.Dispose();
                _inner = Stream.Null;
            }
        }
        return read;
    }

    /// <summary>The first failure an opening, a read or the end check met, or null.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>True while the inner stream can read.</summary>
    public override bool CanRead => _inner?.CanRead ?? _open != null;
    /// <summary>Seekable only when the inner stream is.</summary>
    public override bool CanSeek => _inner?.CanSeek ?? true;
    /// <summary>Always false: local reads are read-only.</summary>
    public override bool CanWrite => false;
    public override long Length => _inner?.Length ?? _length;
    public override long Position
    {
        get => _inner?.Position ?? _position;
        set { if (_inner != null) _inner.Position = value; else _position = value; }
    }
    public override void Flush() => _inner?.Flush();
    public override long Seek(long offset, SeekOrigin origin) => Opened().Seek(offset, origin);
    /// <summary>Not supported: local reads are read-only.</summary>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Not supported: local reads are read-only.</summary>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Reads synchronously, naming the item when the later read fails.</summary>
    public override int Read(byte[] buffer, int offset, int count)
    {
        try { return Checked(Opened().Read(buffer, offset, count), count); }
        catch (Exception error) when (LocalErrors.IsFileFailure(error))
        {
            Failure ??= error; throw;
        }
    }

    /// <summary>Reads synchronously, naming the item when the later read fails.</summary>
    public override int Read(Span<byte> buffer)
    {
        try { return Checked(Opened().Read(buffer), buffer.Length); }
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
            return Checked(await Opened().ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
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

    /// <summary>Disposes the inner stream and opens it no more.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _open = null; _proof?.Dispose(); _inner?.Dispose(); }
        base.Dispose(disposing);
    }

    /// <summary>Disposes the inner stream and opens it no more.</summary>
    public override ValueTask DisposeAsync() { _open = null; _proof?.Dispose(); return _inner?.DisposeAsync() ?? default; }
}

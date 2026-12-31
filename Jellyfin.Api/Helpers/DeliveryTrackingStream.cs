using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// A read-only file stream that notes whether the file's last byte was read, so a file answer can tell a fetch that
/// reached the end (a whole one, or the last range of a resumed one) from one that stopped short.
/// </summary>
public sealed class DeliveryTrackingStream : Stream
{
    private readonly Stream _inner;
    private readonly IDisposable? _lease;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeliveryTrackingStream"/> class.
    /// </summary>
    /// <param name="inner">The file, which this stream owns and disposes.</param>
    /// <param name="lease">What else ends when the file is done with, if anything; disposed after the file.</param>
    public DeliveryTrackingStream(Stream inner, IDisposable? lease = null)
    {
        _inner = inner;
        _lease = lease;
    }

    /// <summary>
    /// Gets a value indicating whether the file's last byte has been read.
    /// </summary>
    public bool ReachedEnd { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => _inner.CanRead;

    /// <inheritdoc />
    public override bool CanSeek => _inner.CanSeek;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _inner.Length;

    /// <inheritdoc />
    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        return Noted(_inner.Read(buffer, offset, count), count);
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        return Noted(_inner.Read(buffer), buffer.Length);
    }

    /// <inheritdoc />
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return Noted(await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false), count);
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        return Noted(await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
            _lease?.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Noted(int read, int asked)
    {
        // The end is reached when a read takes the position to the file's length, or asks for more and gets nothing.
        if ((read > 0 && _inner.Position >= _inner.Length) || (read == 0 && asked > 0))
        {
            ReachedEnd = true;
        }

        return read;
    }
}

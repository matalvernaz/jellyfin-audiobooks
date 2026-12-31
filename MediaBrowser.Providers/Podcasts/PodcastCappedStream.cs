using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// A stream that stops with an <see cref="IOException"/> once more than a set number of bytes have been read from
    /// it. A feed that runs to gigabytes is not a podcast, and reading it whole would take the server's memory.
    /// </summary>
    internal sealed class PodcastCappedStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _most;
        private long _read;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastCappedStream"/> class.
        /// </summary>
        /// <param name="inner">The stream read from, disposed with this one.</param>
        /// <param name="most">The most bytes that may be read.</param>
        public PodcastCappedStream(Stream inner, long most)
        {
            _inner = inner;
            _most = most;
        }

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => Counted(_inner.Read(buffer, offset, count));

        /// <inheritdoc />
        public override int Read(Span<byte> buffer) => Counted(_inner.Read(buffer));

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Counted(await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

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
            }

            base.Dispose(disposing);
        }

        private int Counted(int read)
        {
            _read += read;
            if (_read > _most)
            {
                throw new IOException("The document is larger than a podcast feed may run to.");
            }

            return read;
        }
    }
}

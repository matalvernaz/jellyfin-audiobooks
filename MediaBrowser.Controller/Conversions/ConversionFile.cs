using System;

namespace MediaBrowser.Controller.Conversions
{
    /// <summary>
    /// A finished smaller copy on disk, as the file answer serves it.
    /// </summary>
    /// <param name="Path">Where it is.</param>
    /// <param name="Length">Its size in bytes, as recorded when it was finished.</param>
    /// <param name="ETag">Its strong entity tag, quotes included; the same for as long as the file is kept.</param>
    /// <param name="FinishedAt">When it was finished, for Last-Modified.</param>
    /// <param name="FileName">A name for it, for the download.</param>
    public sealed record ConversionFile(string Path, long Length, string ETag, DateTime FinishedAt, string FileName)
    {
        /// <summary>
        /// Gets what keeps the copy from being taken or let go while its file is sent. Disposed once the answer is done
        /// with the file (or could not open it).
        /// </summary>
        public IDisposable? Lease { get; init; }
    }
}

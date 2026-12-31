#nullable disable

using System;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// What one book's comparison with Audible's chapter lists came to, so a refresh need not ask Audible again.
    /// </summary>
    /// <remarks>
    /// A full refresh lays the file-named chapters down again before the chapter
    /// provider runs, so a match has to be put back on every one: from here, with
    /// no request. A book nothing fitted is not searched for again for
    /// <see cref="AudnexusChapterNamer.RecheckAfter"/>. A record holds only while the
    /// book's files are the files it was made for (<see cref="Fingerprint"/>).
    /// </remarks>
    public class AudibleChapterShapeRecord
    {
        /// <summary>
        /// Gets or sets the book's item id.
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// Gets or sets the files the record was made for: how many, and their whole length in seconds.
        /// </summary>
        public string Fingerprint { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether an edition fitted and the chapters were named from it.
        /// </summary>
        public bool Named { get; set; }

        /// <summary>
        /// Gets or sets the edition that fitted, or null.
        /// </summary>
        public string Asin { get; set; }

        /// <summary>
        /// Gets or sets where in the edition's chapters, credits left out, the first file fitted.
        /// </summary>
        public int Offset { get; set; }

        /// <summary>
        /// Gets or sets the title each file's chapter took, in order; empty when nothing fitted.
        /// </summary>
        public string[] Titles { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets when Audible was last asked.
        /// </summary>
        public DateTime CheckedAt { get; set; }

        /// <summary>
        /// Gets or sets why nothing fitted, in a sentence; null when something did.
        /// </summary>
        public string Reason { get; set; }
    }
}

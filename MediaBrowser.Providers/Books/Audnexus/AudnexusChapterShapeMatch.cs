using System.Collections.Generic;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Where a book's files fit in an edition's chapter list, as <see cref="AudnexusChapterShape.Match"/> found it.
    /// </summary>
    public sealed class AudnexusChapterShapeMatch
    {
        /// <summary>
        /// Gets the position, in the edition's chapters with the credits left out, of the chapter the first file is.
        /// </summary>
        public int Offset { get; init; }

        /// <summary>
        /// Gets the median of the middle files' ratios: the edition's chapter length over the file's.
        /// </summary>
        public double MedianRatio { get; init; }

        /// <summary>
        /// Gets the files, by position, whose ratio strays from the median by more than the tolerance; only ever the first and the last.
        /// </summary>
        public IReadOnlyList<int> Off { get; init; } = new List<int>();

        /// <summary>
        /// Gets the chapter title for each file, in order.
        /// </summary>
        public IReadOnlyList<string> Titles { get; init; } = new List<string>();
    }
}

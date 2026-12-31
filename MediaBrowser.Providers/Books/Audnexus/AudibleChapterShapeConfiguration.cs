#nullable disable

using System;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// The books whose files were compared with Audible's chapter lists, and what each came to.
    /// </summary>
    /// <remarks>
    /// Kept in the server's configuration store under "audiblechapters"
    /// (config/audiblechapters.xml), the way podcast orders are: deleting a book's
    /// record makes its next full refresh compare it afresh.
    /// </remarks>
    public class AudibleChapterShapeConfiguration
    {
        /// <summary>
        /// Gets or sets the books, one record each.
        /// </summary>
        public AudibleChapterShapeRecord[] Books { get; set; } = Array.Empty<AudibleChapterShapeRecord>();
    }
}

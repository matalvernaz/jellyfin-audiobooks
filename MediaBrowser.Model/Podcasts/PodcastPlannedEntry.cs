#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One entry the next fetch would download, and where it would go.
    /// </summary>
    public class PodcastPlannedEntry
    {
        /// <summary>
        /// Gets or sets the entry's id.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Gets or sets the entry's title in its feed.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets when the feed says it came out.
        /// </summary>
        public DateTime? PublishedAt { get; set; }

        /// <summary>
        /// Gets or sets the label of the feed it comes from, or null for the podcast's own feed when it is the only one.
        /// </summary>
        public string Feed { get; set; }

        /// <summary>
        /// Gets or sets the folder it would be written into, relative to the podcast's; empty for the podcast's own.
        /// </summary>
        public string Folder { get; set; }

        /// <summary>
        /// Gets or sets the file name it would get, without extension; null when the folder's own naming decides.
        /// </summary>
        public string FileName { get; set; }

        /// <summary>
        /// Gets or sets the name it would be shown under; null for the feed's title.
        /// </summary>
        public string ShownName { get; set; }

        /// <summary>
        /// Gets or sets why it would be fetched: "new", "asked for", "tried again" or "back catalogue".
        /// </summary>
        public string Why { get; set; }
    }
}

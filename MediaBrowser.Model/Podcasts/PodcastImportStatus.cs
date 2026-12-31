#nullable disable

using System;
using System.Collections.Generic;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// An import of the shows an OPML file lists, and how far it has got.
    /// </summary>
    public class PodcastImportStatus
    {
        /// <summary>
        /// Gets or sets the import's id, for asking about it again.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Gets or sets where the import stands: "reading" while feeds are being decided, then "done" or "failed".
        /// </summary>
        public string State { get; set; }

        /// <summary>
        /// Gets or sets why the import failed, or null.
        /// </summary>
        public string Error { get; set; }

        /// <summary>
        /// Gets or sets how many feeds the file lists, once each.
        /// </summary>
        public int Total { get; set; }

        /// <summary>
        /// Gets or sets how many of them have been decided.
        /// </summary>
        public int Done { get; set; }

        /// <summary>
        /// Gets or sets how many of the added shows have had their first fetch started.
        /// </summary>
        public int Fetching { get; set; }

        /// <summary>
        /// Gets or sets how many shows were added, which is how many first fetches there are to start.
        /// </summary>
        public int Added { get; set; }

        /// <summary>
        /// Gets or sets when the import started.
        /// </summary>
        public DateTime StartedAt { get; set; }

        /// <summary>
        /// Gets or sets when the import finished, or null while it reads.
        /// </summary>
        public DateTime? FinishedAt { get; set; }

        /// <summary>
        /// Gets or sets each feed and what became of it.
        /// </summary>
        public IReadOnlyList<PodcastImportFeed> Feeds { get; set; }
    }
}

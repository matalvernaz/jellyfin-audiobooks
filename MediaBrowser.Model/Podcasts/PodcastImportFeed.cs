#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One feed of an import, and what became of it.
    /// </summary>
    public class PodcastImportFeed
    {
        /// <summary>
        /// Gets or sets the show's name as the file gave it, or the feed's own once it was read.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets the feed's address.
        /// </summary>
        public string FeedUrl { get; set; }

        /// <summary>
        /// Gets or sets what became of it: "waiting", "added", "alreadyHere" or "refused".
        /// </summary>
        public string Outcome { get; set; }

        /// <summary>
        /// Gets or sets why, in a sentence, for a feed already here or refused; null otherwise.
        /// </summary>
        public string Reason { get; set; }

        /// <summary>
        /// Gets or sets the podcast's library item id, for a show added or already here.
        /// </summary>
        public Guid? PodcastId { get; set; }
    }
}

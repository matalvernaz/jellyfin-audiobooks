#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One show a search of Apple's podcast directory found.
    /// </summary>
    public class PodcastSearchResult
    {
        /// <summary>
        /// Gets or sets the show's name.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets who makes it.
        /// </summary>
        public string Author { get; set; }

        /// <summary>
        /// Gets or sets the address of its artwork, on Apple's servers.
        /// </summary>
        public string ArtworkUrl { get; set; }

        /// <summary>
        /// Gets or sets its feed's address: what to preview, or add.
        /// </summary>
        public string FeedUrl { get; set; }

        /// <summary>
        /// Gets or sets how many episodes the directory counts, if it says.
        /// </summary>
        public int? EpisodeCount { get; set; }

        /// <summary>
        /// Gets or sets the directory's genre for it.
        /// </summary>
        public string Genre { get; set; }

        /// <summary>
        /// Gets or sets the show's library item id when it is already here, under this feed however spelled; null otherwise.
        /// </summary>
        public Guid? AlreadyHereId { get; set; }
    }
}

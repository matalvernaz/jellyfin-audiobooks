using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One user's wish to be told about one show's new episodes.
    /// </summary>
    public class PodcastPushShow
    {
        /// <summary>
        /// Gets or sets the user.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// Gets or sets the podcast.
        /// </summary>
        public Guid PodcastId { get; set; }

        /// <summary>
        /// Gets or sets when they asked.
        /// </summary>
        public DateTime Since { get; set; }
    }
}

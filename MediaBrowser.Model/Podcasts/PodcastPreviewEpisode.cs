#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One episode of a feed, as a preview shows it.
    /// </summary>
    public class PodcastPreviewEpisode
    {
        /// <summary>
        /// Gets or sets the episode's title.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets when it came out, if the feed says.
        /// </summary>
        public DateTime? PublishedAt { get; set; }

        /// <summary>
        /// Gets or sets how long it runs, in ticks, if the feed says.
        /// </summary>
        public long? RunTimeTicks { get; set; }
    }
}

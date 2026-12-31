#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One of a podcast's feeds as its status shows it: what it is called and where it is, not its address.
    /// </summary>
    public class PodcastFeedSummary
    {
        /// <summary>
        /// Gets or sets the name the podcast's routes know the feed by, or null for the podcast's own feed when it is the only one.
        /// </summary>
        public string Label { get; set; }

        /// <summary>
        /// Gets or sets the host the feed is fetched from.
        /// </summary>
        public string Host { get; set; }

        /// <summary>
        /// Gets or sets when the feed was added, or null for the feed the podcast was identified by.
        /// </summary>
        public DateTime? AddedAt { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the feed could be read just now.
        /// </summary>
        public bool Readable { get; set; }

        /// <summary>
        /// Gets or sets how many entries it lists.
        /// </summary>
        public int InFeed { get; set; }
    }
}

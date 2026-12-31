#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One of the feeds a podcast's episodes are fetched from.
    /// </summary>
    /// <remarks>
    /// A show can be published in more than one feed: the public one, and a donor
    /// or patron feed with episodes the public one never carries (Mission to
    /// Zyxx's Maximum Fun bonus feed, 2026-10-05). The feeds are listed in the
    /// order they are preferred: an episode two of them carry is fetched once,
    /// from the one listed first.
    /// </remarks>
    public class PodcastFeedSource
    {
        /// <summary>
        /// Gets or sets the feed's address.
        /// </summary>
        /// <remarks>A donor feed's address is a password; it is never shown back, only its host.</remarks>
        public string Url { get; set; }

        /// <summary>
        /// Gets or sets the name the podcast's routes know the feed by ("Public", "Donor").
        /// </summary>
        public string Label { get; set; }

        /// <summary>
        /// Gets or sets when the feed was added to the podcast; null for the feed the podcast was identified by.
        /// </summary>
        /// <remarks>
        /// The server sets it. A feed added later brings only what it publishes
        /// after this, and what is asked for by name: whoever adds a feed often
        /// holds its older episodes already, under names of their own, and they
        /// would otherwise all arrive a second time.
        /// </remarks>
        public DateTime? AddedAt { get; set; }
    }
}

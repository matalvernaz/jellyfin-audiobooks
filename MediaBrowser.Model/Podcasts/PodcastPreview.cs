#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// What a feed is, read before anyone adds it: what the show is, how much of it there is, and what adding it would
    /// download first.
    /// </summary>
    public class PodcastPreview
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
        /// Gets or sets what the feed says the show is, as Markdown, cut short when it runs long.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets the address of its artwork, as the feed gives it.
        /// </summary>
        public string ArtworkUrl { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the feed calls itself serial: meant to be heard from the first episode.
        /// </summary>
        public bool IsSerial { get; set; }

        /// <summary>
        /// Gets or sets how many episodes the feed lists.
        /// </summary>
        public int EpisodeCount { get; set; }

        /// <summary>
        /// Gets or sets what adding the show downloads first: its latest episode, or a serial show's first.
        /// </summary>
        public PodcastPreviewEpisode[] FirstDownload { get; set; } = Array.Empty<PodcastPreviewEpisode>();

        /// <summary>
        /// Gets or sets its newest few episodes, newest first.
        /// </summary>
        public PodcastPreviewEpisode[] Newest { get; set; } = Array.Empty<PodcastPreviewEpisode>();

        /// <summary>
        /// Gets or sets the show's library item id when it is already here, under this feed however spelled; null otherwise.
        /// </summary>
        public Guid? AlreadyHereId { get; set; }

        /// <summary>
        /// Gets or sets how often the show puts out episodes, worked out from this feed; null when none of its episodes has a date.
        /// </summary>
        public PodcastCadence Cadence { get; set; }
    }
}

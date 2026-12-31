#nullable disable

using System;
using System.Collections.Generic;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One episode as its feed lists it.
    /// </summary>
    public class PodcastFeedEpisode
    {
        /// <summary>
        /// Gets or sets the episode's title.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets the feed's own identifier for the episode.
        /// </summary>
        public string Guid { get; set; }

        /// <summary>
        /// Gets or sets the address of the audio file.
        /// </summary>
        public string EnclosureUrl { get; set; }

        /// <summary>
        /// Gets or sets the size of the audio file in bytes, as the feed gives it, or null where it does not.
        /// </summary>
        public long? EnclosureLength { get; set; }

        /// <summary>
        /// Gets or sets the episode's description, with any HTML reduced to text.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets when the episode was published, in UTC.
        /// </summary>
        public DateTime? PublishedAt { get; set; }

        /// <summary>
        /// Gets or sets how long the episode runs, where the feed says.
        /// </summary>
        public TimeSpan? Duration { get; set; }

        /// <summary>
        /// Gets or sets the episode's number within its season, where the feed numbers them.
        /// </summary>
        public int? EpisodeNumber { get; set; }

        /// <summary>
        /// Gets or sets the episode's season, where the feed has seasons.
        /// </summary>
        public int? SeasonNumber { get; set; }

        /// <summary>
        /// Gets or sets what kind of entry the feed says this is (<c>itunes:episodeType</c>): "full", "bonus" or "trailer", or null where it does not say.
        /// </summary>
        public string EpisodeType { get; set; }

        /// <summary>
        /// Gets or sets the transcripts the entry offers (<c>podcast:transcript</c>).
        /// </summary>
        public IReadOnlyList<PodcastTranscriptLink> Transcripts { get; set; } = Array.Empty<PodcastTranscriptLink>();

        /// <summary>
        /// Gets or sets where the entry's JSON chapters are (<c>podcast:chapters</c>), or null.
        /// </summary>
        public string ChaptersUrl { get; set; }

        /// <summary>
        /// Gets or sets the chapters written into the entry itself (Podlove Simple Chapters), in order.
        /// </summary>
        public IReadOnlyList<PodcastChapter> InlineChapters { get; set; } = Array.Empty<PodcastChapter>();

        /// <summary>
        /// Gets the id the entry is known by: its guid, or its audio address when it has none; null when it has neither.
        /// </summary>
        public string Key
        {
            get
            {
                var id = string.IsNullOrWhiteSpace(Guid) ? EnclosureUrl : Guid;
                return string.IsNullOrWhiteSpace(id) ? null : id.Trim();
            }
        }
    }
}

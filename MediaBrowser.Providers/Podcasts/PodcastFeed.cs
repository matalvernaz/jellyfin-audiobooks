#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What a podcast's RSS feed says about the show, and the episodes it currently lists.
    /// </summary>
    /// <remarks>
    /// The feed is the podcast's own description of itself, which is why it is
    /// preferred over a catalogue's: the catalogue got its copy from here.
    /// Everything is a plain string or date already cleaned of markup, so a
    /// provider can hand it straight to an item.
    /// </remarks>
    public class PodcastFeed
    {
        /// <summary>
        /// Gets or sets the podcast's title.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets the podcast's description, with any HTML reduced to text.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets who makes it: the iTunes author, else the managing editor.
        /// </summary>
        public string Author { get; set; }

        /// <summary>
        /// Gets or sets the address of the podcast's artwork.
        /// </summary>
        public string ImageUrl { get; set; }

        /// <summary>
        /// Gets or sets the podcast's home page.
        /// </summary>
        public string Link { get; set; }

        /// <summary>
        /// Gets or sets the feed's language code, as the feed spells it.
        /// </summary>
        public string Language { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the feed calls itself serial: meant to be heard from the first episode.
        /// </summary>
        public bool IsSerial { get; set; }

        /// <summary>
        /// Gets or sets the categories the feed files itself under, parents and children alike, in feed order.
        /// </summary>
        public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the episodes the feed lists, in feed order.
        /// </summary>
        public IReadOnlyList<PodcastFeedEpisode> Episodes { get; set; } = Array.Empty<PodcastFeedEpisode>();

        /// <summary>
        /// Gets the date of the oldest episode the feed lists, or null when none is dated.
        /// </summary>
        /// <remarks>
        /// Only as old as the feed's window. Many feeds list their last hundred
        /// episodes or so, which is why a podcast's start date prefers the
        /// oldest file on disk and takes this only when no file is dated.
        /// </remarks>
        public DateTime? EarliestEpisode
        {
            get
            {
                var dates = EpisodeDates();
                return dates.Count == 0 ? null : dates.Min();
            }
        }

        /// <summary>
        /// Gets the date of the newest episode the feed lists, or null when none is dated.
        /// </summary>
        public DateTime? LatestEpisode
        {
            get
            {
                var dates = EpisodeDates();
                return dates.Count == 0 ? null : dates.Max();
            }
        }

        private List<DateTime> EpisodeDates()
        {
            return Episodes
                .Where(episode => episode.PublishedAt.HasValue)
                .Select(episode => episode.PublishedAt.Value)
                .ToList();
        }
    }
}

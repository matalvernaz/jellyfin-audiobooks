using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What a name said about an episode's place: its season, its number, its date,
    /// and the title left once those are taken out.
    /// </summary>
    public sealed class PodcastEpisodeNumbering
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastEpisodeNumbering"/> class.
        /// </summary>
        /// <param name="season">The season, or null when the name gave none.</param>
        /// <param name="episode">The episode's number within its season, or null.</param>
        /// <param name="date">The date the name began with, or null.</param>
        /// <param name="title">The title once the numbering is removed; the whole name when there was none.</param>
        public PodcastEpisodeNumbering(int? season, int? episode, DateTime? date, string title)
        {
            Season = season;
            Episode = episode;
            Date = date;
            Title = title ?? string.Empty;
        }

        /// <summary>
        /// Gets the season, or null when the name gave none.
        /// </summary>
        public int? Season { get; }

        /// <summary>
        /// Gets the episode's number within its season, or null.
        /// </summary>
        public int? Episode { get; }

        /// <summary>
        /// Gets the date the name began with, or null.
        /// </summary>
        public DateTime? Date { get; }

        /// <summary>
        /// Gets the title once the numbering is removed; the whole name when there was none.
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Gets a value indicating whether the name placed the episode at all.
        /// </summary>
        public bool HasAny => Season.HasValue || Episode.HasValue || Date.HasValue;
    }
}

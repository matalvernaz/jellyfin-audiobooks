using System;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// An episode a fetch pass brought that listeners may be told about.
    /// </summary>
    public class PodcastNewEpisode
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastNewEpisode"/> class.
        /// </summary>
        /// <param name="itemId">The episode's library item.</param>
        /// <param name="name">The episode's name as the library shows it.</param>
        /// <param name="publishedAt">When the feed says it came out.</param>
        public PodcastNewEpisode(Guid itemId, string name, DateTime publishedAt)
        {
            ItemId = itemId;
            Name = name;
            PublishedAt = publishedAt;
        }

        /// <summary>
        /// Gets the episode's library item.
        /// </summary>
        public Guid ItemId { get; }

        /// <summary>
        /// Gets the episode's name as the library shows it.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets when the feed says it came out.
        /// </summary>
        public DateTime PublishedAt { get; }
    }
}

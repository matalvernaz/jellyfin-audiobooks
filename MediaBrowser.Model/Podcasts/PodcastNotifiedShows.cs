using System;
using System.Collections.Generic;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// Every show a listener is told about and can see, sorted by name.
    /// </summary>
    public class PodcastNotifiedShows
    {
        /// <summary>
        /// Gets or sets the shows.
        /// </summary>
        public IReadOnlyList<PodcastNotifiedShow> Shows { get; set; } = Array.Empty<PodcastNotifiedShow>();
    }
}

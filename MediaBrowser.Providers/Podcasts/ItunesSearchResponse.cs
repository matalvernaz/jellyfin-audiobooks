#nullable disable

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// The envelope Apple's search and lookup endpoints answer with.
    /// </summary>
    public class ItunesSearchResponse
    {
        /// <summary>
        /// Gets or sets how many results follow.
        /// </summary>
        [JsonPropertyName("resultCount")]
        public int ResultCount { get; set; }

        /// <summary>
        /// Gets or sets the results.
        /// </summary>
        [JsonPropertyName("results")]
        public IReadOnlyList<ItunesPodcast> Results { get; set; }
    }
}

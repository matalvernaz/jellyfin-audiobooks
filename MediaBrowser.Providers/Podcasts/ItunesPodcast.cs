#nullable disable

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One podcast as Apple's catalogue lists it.
    /// </summary>
    public class ItunesPodcast
    {
        /// <summary>
        /// Gets or sets Apple's identifier for the podcast.
        /// </summary>
        [JsonPropertyName("collectionId")]
        public long CollectionId { get; set; }

        /// <summary>
        /// Gets or sets the podcast's title.
        /// </summary>
        [JsonPropertyName("collectionName")]
        public string CollectionName { get; set; }

        /// <summary>
        /// Gets or sets who makes it.
        /// </summary>
        [JsonPropertyName("artistName")]
        public string ArtistName { get; set; }

        /// <summary>
        /// Gets or sets the podcast's RSS feed, which is what everything else is read from.
        /// </summary>
        [JsonPropertyName("feedUrl")]
        public string FeedUrl { get; set; }

        /// <summary>
        /// Gets or sets the address of the 600-pixel artwork.
        /// </summary>
        [JsonPropertyName("artworkUrl600")]
        public string ArtworkUrl600 { get; set; }

        /// <summary>
        /// Gets or sets the address of the 100-pixel artwork.
        /// </summary>
        [JsonPropertyName("artworkUrl100")]
        public string ArtworkUrl100 { get; set; }

        /// <summary>
        /// Gets or sets the genres Apple files it under, including the word "Podcasts" itself.
        /// </summary>
        [JsonPropertyName("genres")]
        public IReadOnlyList<string> Genres { get; set; }

        /// <summary>
        /// Gets or sets the first genre.
        /// </summary>
        [JsonPropertyName("primaryGenreName")]
        public string PrimaryGenreName { get; set; }

        /// <summary>
        /// Gets or sets when the newest episode was released, as Apple writes dates.
        /// </summary>
        [JsonPropertyName("releaseDate")]
        public string ReleaseDate { get; set; }

        /// <summary>
        /// Gets or sets how many episodes Apple counts.
        /// </summary>
        [JsonPropertyName("trackCount")]
        public int? TrackCount { get; set; }

        /// <summary>
        /// Gets or sets the podcast's page on Apple Podcasts.
        /// </summary>
        [JsonPropertyName("collectionViewUrl")]
        public string CollectionViewUrl { get; set; }
    }
}

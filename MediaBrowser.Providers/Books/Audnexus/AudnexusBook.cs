#nullable disable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets a book as audnex.us describes it.</summary>
    public class AudnexusBook
    {
        /// <summary>Gets or sets the Audible identifier.</summary>
        [JsonPropertyName("asin")]
        public string Asin { get; set; }

        /// <summary>Gets or sets the title.</summary>
        [JsonPropertyName("title")]
        public string Title { get; set; }

        /// <summary>Gets or sets the subtitle, if any.</summary>
        [JsonPropertyName("subtitle")]
        public string Subtitle { get; set; }

        /// <summary>Gets or sets the long description, worth reading aloud.</summary>
        [JsonPropertyName("summary")]
        public string Summary { get; set; }

        /// <summary>Gets or sets the short marketing blurb.</summary>
        [JsonPropertyName("description")]
        public string Description { get; set; }

        /// <summary>Gets or sets who wrote it.</summary>
        [JsonPropertyName("authors")]
        public IReadOnlyList<AudnexusPerson> Authors { get; set; }

        /// <summary>Gets or sets who read it.</summary>
        [JsonPropertyName("narrators")]
        public IReadOnlyList<AudnexusPerson> Narrators { get; set; }

        /// <summary>Gets or sets genres and tags, mixed together.</summary>
        [JsonPropertyName("genres")]
        public IReadOnlyList<AudnexusGenre> Genres { get; set; }

        /// <summary>Gets or sets the series it belongs to, if any.</summary>
        [JsonPropertyName("seriesPrimary")]
        public AudnexusSeries SeriesPrimary { get; set; }

        /// <summary>Gets or sets the publisher.</summary>
        [JsonPropertyName("publisherName")]
        public string PublisherName { get; set; }

        /// <summary>Gets or sets when this recording was published.</summary>
        [JsonPropertyName("releaseDate")]
        public DateTime? ReleaseDate { get; set; }

        /// <summary>Gets or sets how long the recording runs, in minutes.</summary>
        [JsonPropertyName("runtimeLengthMin")]
        public int? RuntimeLengthMin { get; set; }

        /// <summary>Gets or sets cover art URL.</summary>
        [JsonPropertyName("image")]
        public string Image { get; set; }

        /// <summary>Gets or sets the language it is read in.</summary>
        [JsonPropertyName("language")]
        public string Language { get; set; }

        /// <summary>Gets or sets whether it is abridged.</summary>
        [JsonPropertyName("formatType")]
        public string FormatType { get; set; }
    }
}

#nullable disable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets a book's chapters, as Audible publishes them.</summary>
    public class AudnexusChapters
    {
        /// <summary>Gets or sets the Audible identifier.</summary>
        [JsonPropertyName("asin")]
        public string Asin { get; set; }

        /// <summary>Gets or sets length of the Audible intro sting.</summary>
        [JsonPropertyName("brandIntroDurationMs")]
        public long BrandIntroDurationMs { get; set; }

        /// <summary>Gets or sets length of the Audible outro sting.</summary>
        [JsonPropertyName("brandOutroDurationMs")]
        public long BrandOutroDurationMs { get; set; }

        /// <summary>Gets or sets the chapters, in order.</summary>
        [JsonPropertyName("chapters")]
        public IReadOnlyList<AudnexusChapter> Chapters { get; set; }
    }
}

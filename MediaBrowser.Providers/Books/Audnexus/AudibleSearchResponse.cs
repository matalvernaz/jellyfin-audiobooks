#nullable disable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets audible's catalogue search response.</summary>
    public class AudibleSearchResponse
    {
        /// <summary>Gets or sets the catalogue hits.</summary>
        [JsonPropertyName("products")]
        public IReadOnlyList<AudibleProduct> Products { get; set; }
    }
}

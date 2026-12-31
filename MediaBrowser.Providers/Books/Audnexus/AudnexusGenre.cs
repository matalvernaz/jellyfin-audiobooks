#nullable disable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets a genre or tag. Only the ones typed "genre" are real genres.</summary>
    public class AudnexusGenre
    {
        /// <summary>Gets or sets the name.</summary>
        [JsonPropertyName("name")]
        public string Name { get; set; }

        /// <summary>Gets or sets what kind of entry this is: a genre or a tag.</summary>
        [JsonPropertyName("type")]
        public string Type { get; set; }
    }
}

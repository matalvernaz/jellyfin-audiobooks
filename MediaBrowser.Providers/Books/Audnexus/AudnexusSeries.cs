#nullable disable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>The series a book belongs to, and where in it.</summary>
    /// <remarks>
    /// Position is a string because Audible uses "0.5" and "1-4" as often as "3".
    /// </remarks>
    public class AudnexusSeries
    {
        /// <summary>Gets or sets the name.</summary>
        [JsonPropertyName("name")]
        public string Name { get; set; }

        /// <summary>Gets or sets where in the series, as Audible writes it.</summary>
        [JsonPropertyName("position")]
        public string Position { get; set; }
    }
}

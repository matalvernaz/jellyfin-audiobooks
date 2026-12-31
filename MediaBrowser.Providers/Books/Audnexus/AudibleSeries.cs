#nullable disable

using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Gets or sets one series entry as Audible's own catalogue writes it.
    /// </summary>
    /// <remarks>
    /// Not <see cref="AudnexusSeries"/>. The two services describe the same
    /// thing under different names — audnex.us says name and position, Audible
    /// says title and sequence — and sharing one type would mean a property
    /// that is null on whichever service answered.
    /// </remarks>
    public class AudibleSeries
    {
        /// <summary>Gets or sets the Audible identifier for the series.</summary>
        [JsonPropertyName("asin")]
        public string Asin { get; set; }

        /// <summary>Gets or sets the series name.</summary>
        [JsonPropertyName("title")]
        public string Title { get; set; }

        /// <summary>Gets or sets where this book sits in the series.</summary>
        [JsonPropertyName("sequence")]
        public string Sequence { get; set; }
    }
}

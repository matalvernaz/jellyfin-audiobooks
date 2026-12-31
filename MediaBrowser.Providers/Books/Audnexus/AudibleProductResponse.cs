#nullable disable

using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets audible's response to a lookup of one ASIN.</summary>
    public class AudibleProductResponse
    {
        /// <summary>Gets or sets the record, which may be a stub.</summary>
        /// <remarks>
        /// A marketplace that does not stock the ASIN still answers 200, with a
        /// product carrying nothing but the asin it was asked about. So the
        /// caller decides it got an answer by looking at the fields it wanted,
        /// never at the status code.
        /// </remarks>
        [JsonPropertyName("product")]
        public AudibleProduct Product { get; set; }
    }
}

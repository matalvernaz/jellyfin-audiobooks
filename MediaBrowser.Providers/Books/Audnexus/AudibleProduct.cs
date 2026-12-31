#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets one catalogue hit — enough to identify a book, not to describe it.</summary>
    public class AudibleProduct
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

        /// <summary>Gets or sets who wrote it.</summary>
        [JsonPropertyName("authors")]
        public IReadOnlyList<AudnexusPerson> Authors { get; set; }

        /// <summary>Gets or sets who read it.</summary>
        /// <remarks>
        /// Only populated when the request asked for the `contributors`
        /// response group, which it does. Missing this field is what made the
        /// catalogue fallback recover a book's series and leave silence where
        /// the narrator should be -- the field the author/narrator screen was
        /// built to show, and the one that distinguishes two editions of the
        /// same book kept on purpose.
        /// </remarks>
        [JsonPropertyName("narrators")]
        public IReadOnlyList<AudnexusPerson> Narrators { get; set; }

        /// <summary>Gets or sets who published it.</summary>
        [JsonPropertyName("publisher_name")]
        public string PublisherName { get; set; }

        /// <summary>Gets or sets the cover art Audible holds, largest last.</summary>
        /// <remarks>
        /// Needs the `media` response group. audnex.us is asked for a cover
        /// first and answers for most books; this is the same fallback the
        /// metadata takes, for the books it does not carry.
        /// </remarks>
        [JsonPropertyName("product_images")]
        public IReadOnlyDictionary<string, string> ProductImages { get; set; }

        /// <summary>
        /// Gets the largest cover Audible holds, or null where it holds none.
        /// </summary>
        /// <remarks>
        /// The keys are pixel widths written as text. Taking the greatest by
        /// number rather than the last entry, because a dictionary deserialised
        /// from JSON has no order worth relying on and "largest last" is a
        /// statement about how Audible writes it, not a guarantee.
        /// </remarks>
        [JsonIgnore]
        public string LargestImage
        {
            get
            {
                if (ProductImages is null || ProductImages.Count == 0)
                {
                    return null;
                }

                string best = null;
                var bestWidth = -1;
                foreach (var pair in ProductImages)
                {
                    if (string.IsNullOrWhiteSpace(pair.Value))
                    {
                        continue;
                    }

                    // An unparseable key still beats having nothing at all, so
                    // it counts as width zero rather than being discarded.
                    var width = int.TryParse(pair.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        ? parsed
                        : 0;
                    if (width > bestWidth)
                    {
                        bestWidth = width;
                        best = pair.Value;
                    }
                }

                return best;
            }
        }

        /// <summary>Gets or sets how long the recording runs, in minutes.</summary>
        [JsonPropertyName("runtime_length_min")]
        public int? RuntimeLengthMin { get; set; }

        /// <summary>Gets or sets the day this edition was released, as Audible writes it: yyyy-MM-dd.</summary>
        /// <remarks>
        /// Needs the `product_attrs` response group on a search; a product
        /// lookup returns it with the groups it already asks for. Read through
        /// <see cref="AudnexusMatch.ReleaseDate(string)"/>, which refuses the
        /// placeholder an announced volume carries.
        /// </remarks>
        [JsonPropertyName("release_date")]
        public string ReleaseDate { get; set; }

        /// <summary>Gets or sets the series this book belongs to, if any.</summary>
        /// <remarks>
        /// Only populated when the request asked for the `series` response
        /// group. Audible returns a list because a book can sit in a series and
        /// a sub-series at once; the first entry is the one it leads with.
        /// </remarks>
        [JsonPropertyName("series")]
        public IReadOnlyList<AudibleSeries> Series { get; set; }
    }
}

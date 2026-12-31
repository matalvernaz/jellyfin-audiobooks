#nullable disable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>Gets or sets one chapter.</summary>
    public class AudnexusChapter
    {
        /// <summary>Gets or sets the title.</summary>
        [JsonPropertyName("title")]
        public string Title { get; set; }

        /// <summary>Gets or sets where the chapter starts.</summary>
        [JsonPropertyName("startOffsetMs")]
        public long StartOffsetMs { get; set; }

        /// <summary>Gets or sets how long the chapter runs.</summary>
        [JsonPropertyName("lengthMs")]
        public long LengthMs { get; set; }
    }
}

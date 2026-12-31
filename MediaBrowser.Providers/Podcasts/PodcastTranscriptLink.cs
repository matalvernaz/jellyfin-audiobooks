namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One transcript a feed entry offers: a <c>podcast:transcript</c> element.
    /// </summary>
    public sealed class PodcastTranscriptLink
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastTranscriptLink"/> class.
        /// </summary>
        /// <param name="url">Where the transcript is.</param>
        /// <param name="type">Its media type, such as text/vtt, or null when the feed did not say.</param>
        /// <param name="language">Its language, or null.</param>
        /// <param name="rel">Its relation; "captions" marks one timed for display.</param>
        public PodcastTranscriptLink(string url, string? type, string? language, string? rel)
        {
            Url = url;
            Type = type;
            Language = language;
            Rel = rel;
        }

        /// <summary>
        /// Gets where the transcript is.
        /// </summary>
        public string Url { get; }

        /// <summary>
        /// Gets its media type, or null.
        /// </summary>
        public string? Type { get; }

        /// <summary>
        /// Gets its language, or null.
        /// </summary>
        public string? Language { get; }

        /// <summary>
        /// Gets its relation, or null.
        /// </summary>
        public string? Rel { get; }
    }
}

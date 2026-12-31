namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One feed an OPML file lists.
    /// </summary>
    public sealed class PodcastOpmlFeed
    {
        /// <summary>
        /// Gets the show's name as the file gives it, or empty when it gives none.
        /// </summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>
        /// Gets the feed's address, in its canonical spelling.
        /// </summary>
        public string Url { get; init; } = string.Empty;
    }
}

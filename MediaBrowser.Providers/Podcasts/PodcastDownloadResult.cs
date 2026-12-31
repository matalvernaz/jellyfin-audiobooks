namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// How one attempt to download a feed entry ended.
    /// </summary>
    public sealed class PodcastDownloadResult
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastDownloadResult"/> class.
        /// </summary>
        /// <param name="path">The file's path, or null when nothing usable arrived.</param>
        /// <param name="error">What went wrong, in a sentence, or null when nothing did.</param>
        /// <param name="gone">Whether the server said the address no longer exists, which a retry will not change.</param>
        public PodcastDownloadResult(string? path, string? error, bool gone)
        {
            Path = path;
            Error = error;
            Gone = gone;
        }

        /// <summary>
        /// Gets the file's path, or null when nothing usable arrived.
        /// </summary>
        public string? Path { get; }

        /// <summary>
        /// Gets what went wrong, in a sentence, or null when nothing did.
        /// </summary>
        public string? Error { get; }

        /// <summary>
        /// Gets a value indicating whether the server said the address no longer exists (404 or 410).
        /// </summary>
        public bool Gone { get; }
    }
}

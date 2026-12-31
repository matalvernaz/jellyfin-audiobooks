namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Where one new episode is written, and what it is called. See <see cref="PodcastFiling"/>.
    /// </summary>
    public sealed class PodcastFilingPlace
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFilingPlace"/> class.
        /// </summary>
        /// <param name="folder">The full path of the folder to write into.</param>
        /// <param name="stem">The file's name without its extension, or null to name it the way the folder's files are named.</param>
        /// <param name="shownName">The title to show it under in place of the feed's, or null to show the feed's.</param>
        public PodcastFilingPlace(string folder, string? stem, string? shownName)
        {
            Folder = folder;
            Stem = stem;
            ShownName = shownName;
        }

        /// <summary>
        /// Gets the full path of the folder to write into.
        /// </summary>
        public string Folder { get; }

        /// <summary>
        /// Gets the file's name without its extension, or null to name it the way the folder's files are named.
        /// </summary>
        public string? Stem { get; }

        /// <summary>
        /// Gets the title to show the episode under in place of the feed's, or null to show the feed's.
        /// </summary>
        public string? ShownName { get; }
    }
}

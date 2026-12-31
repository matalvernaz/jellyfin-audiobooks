namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// How the files in one podcast's folder are named, so a new file can be named the same way.
    /// </summary>
    public enum PodcastFileNameStyle
    {
        /// <summary>
        /// "2026-07-02 - Title.mp3": the date first, so a folder lists in order. What a new folder gets.
        /// </summary>
        Dated = 0,

        /// <summary>
        /// "Title.mp3", with the characters a file name cannot hold replaced by their full-width look-alikes.
        /// </summary>
        Plain = 1,

        /// <summary>
        /// "SCP-4004-“A-Dream-Come-True”.mp3": words joined with dashes and most punctuation dropped, as one older downloader wrote.
        /// </summary>
        Hyphenated = 2,

        /// <summary>
        /// "Chapter 42_ Speedrun.mp3": letters, digits, spaces and ' . , ( ) - &amp; kept, anything else an underscore, trailing ones dropped, as another downloader wrote.
        /// </summary>
        Underscored = 3,
    }
}

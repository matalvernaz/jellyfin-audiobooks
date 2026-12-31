namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// The kinds of thing new to the library that are told about one notice per kind.
    /// </summary>
    public enum LibraryNoticeKind
    {
        /// <summary>
        /// Films.
        /// </summary>
        Films = 0,

        /// <summary>
        /// TV shows (the shows themselves, not their episodes).
        /// </summary>
        Shows = 1,

        /// <summary>
        /// Audiobooks.
        /// </summary>
        Books = 2
    }
}

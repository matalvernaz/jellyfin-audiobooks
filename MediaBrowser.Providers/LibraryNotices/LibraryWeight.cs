namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// What weighing one item the library made found.
    /// </summary>
    internal enum LibraryWeight
    {
        /// <summary>
        /// New to the library.
        /// </summary>
        New = 0,

        /// <summary>
        /// The library has had it before.
        /// </summary>
        Known = 1,

        /// <summary>
        /// Nothing to know it by again (an episode with no number, a film or book with no id), so never told about.
        /// </summary>
        Untold = 2
    }
}

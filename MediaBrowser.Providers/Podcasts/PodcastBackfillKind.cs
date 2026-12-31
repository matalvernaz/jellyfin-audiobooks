namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// How much of a podcast's back catalogue an order asks for.
    /// </summary>
    public enum PodcastBackfillKind
    {
        /// <summary>
        /// None of it: only what comes out from now on.
        /// </summary>
        None = 0,

        /// <summary>
        /// Every entry the feed lists.
        /// </summary>
        All = 1,

        /// <summary>
        /// The newest few.
        /// </summary>
        Latest = 2,

        /// <summary>
        /// The oldest few: where a serial story starts.
        /// </summary>
        First = 3,
    }
}

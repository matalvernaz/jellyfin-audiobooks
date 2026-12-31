namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// What became of a keyholder's request to change who added a show.
    /// </summary>
    public enum PodcastHandOverOutcome
    {
        /// <summary>
        /// The show's order now says the new person added it.
        /// </summary>
        Changed = 0,

        /// <summary>
        /// The show is no longer in the library: it was removed, so there is nothing to hand over.
        /// </summary>
        Gone = 1,

        /// <summary>
        /// The show has no order on the server, so there is nothing to hand over; none is made for it.
        /// </summary>
        NoOrder = 2,

        /// <summary>
        /// A fetch of the show was still downloading when the change had waited as long as it waits, so nothing changed.
        /// </summary>
        StillFetching = 3,
    }
}

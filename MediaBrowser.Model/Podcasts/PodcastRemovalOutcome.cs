namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// What became of a request to remove a show.
    /// </summary>
    public enum PodcastRemovalOutcome
    {
        /// <summary>
        /// The show, its order and its folder are gone.
        /// </summary>
        Removed = 0,

        /// <summary>
        /// Only a keyholder or the person who added the show may remove it.
        /// </summary>
        NotYours = 1,

        /// <summary>
        /// The show's folder is not inside the podcasts library's folder, so nothing is removed.
        /// </summary>
        OutsideTheLibrary = 2,

        /// <summary>
        /// The folder holds audio the server did not fetch for this show (filed by hand, or not yet in the library), so nothing is removed.
        /// </summary>
        HoldsOtherFiles = 3,

        /// <summary>
        /// Somebody is playing the show, found once any fetch of it had finished, so nothing is removed.
        /// </summary>
        SomeoneIsPlaying = 4,

        /// <summary>
        /// A fetch of the show was still downloading when the removal had waited as long as it waits, so nothing is removed.
        /// </summary>
        StillFetching = 5,
    }
}

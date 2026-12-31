namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// A show's standing as the person asking may know it: whether it is followed, and what they may do about it.
    /// </summary>
    /// <remarks>
    /// Carries no feed address and no errors: a donor feed's address is a password, and this is for anyone.
    /// </remarks>
    public class PodcastStanding
    {
        /// <summary>
        /// Gets or sets a value indicating whether new episodes of the show are fetched as they come out.
        /// </summary>
        public bool Following { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the person asking added the show.
        /// </summary>
        public bool AddedByMe { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the person asking may start or stop following it, and choose whether its
        /// trailers and announcements are kept out: a keyholder, or the person who added it.
        /// </summary>
        public bool CanChangeFollowing { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the show's trailers and announcements are kept out: never fetched, and not
        /// listed for anyone but a keyholder.
        /// </summary>
        public bool SkipsTrailers { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the person asking may remove it: a keyholder, or the person who added it.
        /// </summary>
        public bool CanRemove { get; set; }

        /// <summary>
        /// Gets or sets how often the show puts out episodes, as its feeds last said; null until a look at them has worked it
        /// out, or when none of its episodes has a date.
        /// </summary>
        public PodcastCadence? Cadence { get; set; }
    }
}

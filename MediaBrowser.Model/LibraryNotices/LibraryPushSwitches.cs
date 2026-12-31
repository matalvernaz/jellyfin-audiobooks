namespace MediaBrowser.Model.LibraryNotices
{
    /// <summary>
    /// What a user asked to be told about the library, beside the podcast shows: each switch is off until they turn it on.
    /// </summary>
    public class LibraryPushSwitches
    {
        /// <summary>
        /// Gets or sets a value indicating whether the user is told about new episodes of shows they are watching: a
        /// show they starred, or one they played an episode of lately.
        /// </summary>
        public bool Episodes { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether each new episode is its own notice, told as soon as it is weighed. Off,
        /// a show's new episodes come together: one notice per show per quiet period, and its next ones wait for the
        /// hold (<see cref="ShowHoldHours"/>), so a season arriving a file at a time is not a notice per file.
        /// </summary>
        public bool EachEpisode { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the user is told about films new to the library.
        /// </summary>
        public bool Films { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the user is told about TV shows new to the library (the shows, not their episodes).
        /// </summary>
        public bool Shows { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the user is told about audiobooks new to the library.
        /// </summary>
        public bool Books { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the user is told when audio description is added to something.
        /// </summary>
        public bool Described { get; set; }

        /// <summary>
        /// Gets or sets how many hours a show's next episodes wait after a notice about its new ones, for those who have
        /// them together; 0 when they never wait. The server's setting, not the user's: shown so the app can say it.
        /// </summary>
        public int ShowHoldHours { get; set; }
    }
}

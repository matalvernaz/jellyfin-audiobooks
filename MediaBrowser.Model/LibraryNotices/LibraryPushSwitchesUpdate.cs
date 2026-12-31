namespace MediaBrowser.Model.LibraryNotices
{
    /// <summary>
    /// A change to some of a user's library switches: a switch left out (null) keeps its value.
    /// </summary>
    /// <remarks>
    /// One switch at a time is the app's way (each switch writes its own value), so a change never carries the others:
    /// two switches turned at once must not put each other back (2026-10-31).
    /// </remarks>
    public class LibraryPushSwitchesUpdate
    {
        /// <summary>
        /// Gets or sets the new-episodes switch, or null to leave it.
        /// </summary>
        public bool? Episodes { get; set; }

        /// <summary>
        /// Gets or sets whether each new episode is its own notice, or null to leave it.
        /// </summary>
        public bool? EachEpisode { get; set; }

        /// <summary>
        /// Gets or sets the new-films switch, or null to leave it.
        /// </summary>
        public bool? Films { get; set; }

        /// <summary>
        /// Gets or sets the new-TV-shows switch, or null to leave it.
        /// </summary>
        public bool? Shows { get; set; }

        /// <summary>
        /// Gets or sets the new-audiobooks switch, or null to leave it.
        /// </summary>
        public bool? Books { get; set; }

        /// <summary>
        /// Gets or sets the audio-description switch, or null to leave it.
        /// </summary>
        public bool? Described { get; set; }
    }
}

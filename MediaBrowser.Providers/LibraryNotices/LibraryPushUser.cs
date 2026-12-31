using System;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// One user's library switches, as librarypush.xml keeps them.
    /// </summary>
    public class LibraryPushUser
    {
        /// <summary>
        /// Gets or sets the user.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether they are told about new episodes of shows they are watching.
        /// </summary>
        public bool Episodes { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether each new episode is its own notice rather than one per show.
        /// </summary>
        public bool EachEpisode { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether they are told about new films.
        /// </summary>
        public bool Films { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether they are told about new TV shows.
        /// </summary>
        public bool Shows { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether they are told about new audiobooks.
        /// </summary>
        public bool Books { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether they are told when audio description is added.
        /// </summary>
        public bool Described { get; set; }

        /// <summary>
        /// Gets or sets when they last changed a switch.
        /// </summary>
        public DateTime ChangedAt { get; set; }

        /// <summary>
        /// Gets a value indicating whether any switch that sends something is on.
        /// </summary>
        public bool AnyOn => Episodes || Films || Shows || Books || Described;

        /// <summary>
        /// Gets a value indicating whether the entry holds anything worth keeping: a switch on, or the choice of every
        /// episode on its own, which sends nothing by itself but is still the user's choice when they turn episodes on again.
        /// </summary>
        public bool Kept => AnyOn || EachEpisode;
    }
}

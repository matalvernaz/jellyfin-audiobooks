namespace MediaBrowser.Model.LibraryNotices
{
    /// <summary>
    /// What one library notice to the people who asked for it came to.
    /// </summary>
    public class LibraryNoticeResult
    {
        /// <summary>
        /// Gets or sets how many users it was for: they have the switch on and can see at least one of the items. In the
        /// server's log-only mode, how many it would have been sent to.
        /// </summary>
        public int Told { get; set; }

        /// <summary>
        /// Gets or sets how many devices Apple accepted it for.
        /// </summary>
        public int Sent { get; set; }

        /// <summary>
        /// Gets or sets how many devices it could not be sent to this time (the device is kept).
        /// </summary>
        public int Failed { get; set; }

        /// <summary>
        /// Gets or sets how many devices were dropped because Apple said their token is no longer good.
        /// </summary>
        public int Dropped { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the server only wrote it in its log (the mode is "Log"), so nothing was sent.
        /// </summary>
        public bool LoggedOnly { get; set; }
    }
}

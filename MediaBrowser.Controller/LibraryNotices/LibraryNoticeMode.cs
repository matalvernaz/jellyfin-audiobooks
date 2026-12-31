namespace MediaBrowser.Controller.LibraryNotices
{
    /// <summary>
    /// Whether the server tells people about what the library gets.
    /// </summary>
    public enum LibraryNoticeMode
    {
        /// <summary>
        /// Nothing at all: nothing is watched, written or sent, and the app is told the server has no library notices.
        /// </summary>
        Off = 0,

        /// <summary>
        /// Everything but the sending: each notice that would go is written in the server's log instead.
        /// </summary>
        Log = 1,

        /// <summary>
        /// Notices are sent.
        /// </summary>
        On = 2
    }
}

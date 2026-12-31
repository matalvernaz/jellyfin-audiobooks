#nullable disable

using System;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// Everything librarypush.xml holds: who asked to be told what about the library.
    /// </summary>
    /// <remarks>
    /// A file of its own, never part of podcastpush.xml, so that an older server, which knows only that file, reads it
    /// exactly as before and never writes these switches away; and not a named configuration, which any signed-in user
    /// can read (2026-10-31).
    /// </remarks>
    public class LibraryPushState
    {
        /// <summary>
        /// Gets or sets the users with at least one switch on.
        /// </summary>
        public LibraryPushUser[] Users { get; set; } = Array.Empty<LibraryPushUser>();
    }
}

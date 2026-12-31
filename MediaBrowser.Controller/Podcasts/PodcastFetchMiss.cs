#nullable disable

using System;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// One feed entry the fetcher chose and could not get.
    /// </summary>
    /// <remarks>
    /// Kept on the podcast's order so the entry is tried again at later passes
    /// whatever has arrived since: what counts as "new" is bounded by the newest
    /// episode held, and a failure older than a success would otherwise fall
    /// below that bound and never be asked for again. After enough attempts the
    /// entry is given up on and left out of every plan until somebody asks for
    /// the podcast to be fetched again, so an address that is gone for good is
    /// not knocked on every six hours forever.
    /// </remarks>
    public class PodcastFetchMiss
    {
        /// <summary>
        /// Gets or sets the entry's id: its guid, or its audio address when it has none.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Gets or sets how many passes have tried and failed.
        /// </summary>
        public int Attempts { get; set; }

        /// <summary>
        /// Gets or sets when the first attempt failed.
        /// </summary>
        public DateTime? FirstMissedAt { get; set; }

        /// <summary>
        /// Gets or sets when the latest attempt failed.
        /// </summary>
        public DateTime? LastMissedAt { get; set; }

        /// <summary>
        /// Gets or sets what went wrong at the latest attempt, in a sentence.
        /// </summary>
        public string Error { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the entry is no longer tried.
        /// </summary>
        public bool GivenUp { get; set; }
    }
}

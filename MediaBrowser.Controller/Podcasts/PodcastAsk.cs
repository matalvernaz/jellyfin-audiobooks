#nullable disable

using System;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// One listener's request for one feed entry: who asked, and when.
    /// </summary>
    /// <remarks>
    /// Kept on the podcast's order after the entry arrives, unlike
    /// <see cref="PodcastSubscription.Wanted"/>, because it is also what keeps the
    /// episode: a podcast that keeps only its newest few does not remove an
    /// episode somebody asked for until they have played it to the end. A record
    /// is dropped once every listener who asked has played the episode, or once
    /// the entry is on none of the podcast's feeds. An ask made with an API key
    /// (a script, an administrator's tool) is nobody's: its record has an empty
    /// <see cref="AskedBy"/>, and it keeps the episode until anyone has played it
    /// to the end.
    /// </remarks>
    public class PodcastAsk
    {
        /// <summary>
        /// Gets or sets the entry's id: its guid, or its audio address when it has none.
        /// </summary>
        public string EntryId { get; set; }

        /// <summary>
        /// Gets or sets the user who asked; empty for an API key, which is anyone's ask.
        /// </summary>
        public Guid AskedBy { get; set; }

        /// <summary>
        /// Gets or sets when they last asked.
        /// </summary>
        public DateTime? AskedAt { get; set; }
    }
}

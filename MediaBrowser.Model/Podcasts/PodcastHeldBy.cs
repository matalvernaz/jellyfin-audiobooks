#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// A feed entry somebody holds under a name of their own: the library episode that is it, said by an administrator.
    /// </summary>
    /// <remarks>
    /// Files somebody named by hand keep their names, dates and numbering: they are
    /// never re-identified or renamed. Neither name nor id ties them to their feed
    /// entries, so the feed list showed those entries as not here, a second time.
    /// This says which episode holds which entry, on the order and not on the
    /// episode, so nothing about the episode changes: the entry counts as held, is
    /// never fetched, and the list names the episode as its holder.
    /// </remarks>
    public class PodcastHeldBy
    {
        /// <summary>
        /// Gets or sets the entry's id, the one the feed list gives it.
        /// </summary>
        public string EntryId { get; set; }

        /// <summary>
        /// Gets or sets the library episode that holds it.
        /// </summary>
        public Guid ItemId { get; set; }
    }
}

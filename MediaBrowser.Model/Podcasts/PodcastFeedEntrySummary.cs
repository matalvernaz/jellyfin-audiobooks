#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One entry of a podcast's feeds as a listener chooses among them: what it is, whether it is here, and where it would go.
    /// </summary>
    /// <remarks>
    /// The list an app offers for "get this one": a feed's older episodes without
    /// ordering the whole back catalogue (Mission to Zyxx, 2026-10-05).
    /// </remarks>
    public class PodcastFeedEntrySummary
    {
        /// <summary>
        /// Gets or sets the entry's id, the one <see cref="PodcastWantedEntry.Id"/> takes.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Gets or sets the entry's title in its feed.
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets when the feed says it came out.
        /// </summary>
        public DateTime? PublishedAt { get; set; }

        /// <summary>
        /// Gets or sets how long it runs, in seconds, where the feed says.
        /// </summary>
        public int? RunTimeSeconds { get; set; }

        /// <summary>
        /// Gets or sets what kind of entry the feed says it is: "full", "bonus", "trailer", or null.
        /// </summary>
        public string Type { get; set; }

        /// <summary>
        /// Gets or sets the label of the feed it comes from, or null for the podcast's own feed when it is the only one.
        /// </summary>
        public string Feed { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the podcast's folder holds it already.
        /// </summary>
        public bool Held { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the podcast's routes keep it out (a trailer, an announcement); asking for it by name fetches it all the same.
        /// </summary>
        public bool Excluded { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the next fetch would bring it unasked.
        /// </summary>
        public bool Coming { get; set; }

        /// <summary>
        /// Gets or sets the folder, relative to the podcast's, a route would file it in; empty for the podcast's own folder.
        /// </summary>
        public string Folder { get; set; }

        /// <summary>
        /// Gets or sets the library episode that holds the entry, as an id in the "N" form every other id takes; null when the entry is not held.
        /// </summary>
        /// <remarks>
        /// Null for a moment after an entry arrives as well: the file is there and
        /// the library has not taken it in yet. An app waiting to play what it asked
        /// for waits for this.
        /// </remarks>
        public string ItemId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the user asking for the list has asked for this entry and it has not arrived yet.
        /// </summary>
        public bool AskedByMe { get; set; }
    }
}

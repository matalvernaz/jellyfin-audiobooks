#nullable disable

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// One feed entry's show notes, for a listener choosing whether to get it.
    /// </summary>
    public class PodcastEntryNotes
    {
        /// <summary>
        /// Gets or sets the entry's id.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Gets or sets the show notes, in the Markdown the fetcher writes to an episode; empty when the feed has none.
        /// </summary>
        public string Overview { get; set; }
    }
}

using System.Collections.Generic;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What one pass over a podcast's feed should fetch, and why nothing when nothing.
    /// </summary>
    public sealed class PodcastFetchDecision
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFetchDecision"/> class.
        /// </summary>
        /// <param name="entries">The entries to fetch, in the order the pass fetches them.</param>
        /// <param name="present">How many of the feed's entries the folder already holds.</param>
        /// <param name="reason">Why nothing is fetched, in a sentence; empty when something is.</param>
        public PodcastFetchDecision(IReadOnlyList<PodcastFeedEpisode> entries, int present, string reason)
            : this(entries, present, reason, null, null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFetchDecision"/> class.
        /// </summary>
        /// <param name="entries">The entries to fetch, in the order the pass fetches them.</param>
        /// <param name="present">How many of the feed's entries the folder already holds.</param>
        /// <param name="reason">Why nothing is fetched, in a sentence; empty when something is.</param>
        /// <param name="why">Why each entry is fetched (see <see cref="PodcastFetchPlan"/>'s reasons); null for none given.</param>
        /// <param name="held">The entries the folder holds; null for none given.</param>
        /// <param name="holders">The file that holds each entry held; null for none given.</param>
        /// <param name="newestHeld">The release date of the newest entry the folder holds exactly, or null.</param>
        /// <param name="newEntries">The entries that are new since the folder was last followed, whatever else chose them; null for none given.</param>
        public PodcastFetchDecision(
            IReadOnlyList<PodcastFeedEpisode> entries,
            int present,
            string reason,
            IReadOnlyDictionary<PodcastFeedEpisode, string>? why,
            IReadOnlyCollection<PodcastFeedEpisode>? held,
            IReadOnlyDictionary<PodcastFeedEpisode, PodcastLocalFile>? holders = null,
            System.DateTime? newestHeld = null,
            IReadOnlyCollection<PodcastFeedEpisode>? newEntries = null)
        {
            Entries = entries;
            Present = present;
            Reason = reason;
            Why = why ?? new Dictionary<PodcastFeedEpisode, string>();
            Held = held ?? System.Array.Empty<PodcastFeedEpisode>();
            Holders = holders ?? new Dictionary<PodcastFeedEpisode, PodcastLocalFile>();
            NewestHeld = newestHeld;
            New = new HashSet<PodcastFeedEpisode>(newEntries ?? System.Array.Empty<PodcastFeedEpisode>(), ReferenceEqualityComparer.Instance);
        }

        /// <summary>
        /// Gets the entries to fetch, in the order the pass fetches them: asked for, new (oldest first), tried again, back catalogue (newest first, unless it is a serial's first episodes or the podcast's routes number files as they arrive).
        /// </summary>
        public IReadOnlyList<PodcastFeedEpisode> Entries { get; }

        /// <summary>
        /// Gets how many of the feed's entries the folder already holds.
        /// </summary>
        public int Present { get; }

        /// <summary>
        /// Gets why nothing is fetched, in a sentence; empty when something is.
        /// </summary>
        public string Reason { get; }

        /// <summary>
        /// Gets why each entry is fetched: "new", "asked for", "tried again" or "back catalogue".
        /// </summary>
        public IReadOnlyDictionary<PodcastFeedEpisode, string> Why { get; }

        /// <summary>
        /// Gets the entries that came out since the folder was last followed, whatever else chose them: one
        /// somebody asked for before the pass found it is new all the same, which <see cref="Why"/> cannot say
        /// (its first reason wins). What a pass announces.
        /// </summary>
        public IReadOnlySet<PodcastFeedEpisode> New { get; }

        /// <summary>
        /// Gets the entries the folder holds: exactly, by the looser rule, or by an administrator's word.
        /// </summary>
        public IReadOnlyCollection<PodcastFeedEpisode> Held { get; }

        /// <summary>
        /// Gets the file that holds each entry held.
        /// </summary>
        public IReadOnlyDictionary<PodcastFeedEpisode, PodcastLocalFile> Holders { get; }

        /// <summary>
        /// Gets the release date of the newest entry the folder holds exactly (by the id the library matched, or by name), or null; what a pass records as how far the folder has been followed.
        /// </summary>
        public System.DateTime? NewestHeld { get; }
    }
}

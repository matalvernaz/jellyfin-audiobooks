#nullable disable

using System;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// One podcast's standing order: whether new episodes are fetched, and what of the back catalogue was asked for.
    /// </summary>
    /// <remarks>
    /// Keyed on the feed rather than the library item, because an item can be
    /// deleted and re-created by a library rebuild and the order should survive
    /// that; the item id is kept beside it for convenience only.
    /// </remarks>
    public class PodcastSubscription
    {
        /// <summary>
        /// Gets or sets the feed's address, which the order is keyed on.
        /// </summary>
        public string FeedUrl { get; set; }

        /// <summary>
        /// Gets or sets the library item the order was last seen attached to.
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether entries that come out from now on are fetched.
        /// </summary>
        public bool Subscribed { get; set; } = true;

        /// <summary>
        /// Gets or sets how much of the back catalogue is still to be fetched: "all", "latest:N", or empty once done or never asked.
        /// </summary>
        public string Backfill { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets when the order was placed. Under a plain subscription, only entries newer than this (or than the newest episode already held) are fetched.
        /// </summary>
        public DateTime? SubscribedAt { get; set; }

        /// <summary>
        /// Gets or sets the moment before which nothing counts as new, whatever is held: when somebody added the show.
        /// </summary>
        /// <remarks>
        /// Set only when the order is created by somebody adding a show, never later. A serial
        /// show starts with its first episode, and without this its old date would make the
        /// rest of the back catalogue look new. Orders made before it existed have none and
        /// follow as they always have.
        /// </remarks>
        public DateTime? FollowFrom { get; set; }

        /// <summary>
        /// Gets or sets who added the show, or null for an order no listener placed (made before this was kept, by a keyholder's tool, or for a folder the library identified).
        /// </summary>
        /// <remarks>
        /// The person who added a show may stop following it or remove it, as a keyholder may.
        /// </remarks>
        public Guid? AddedBy { get; set; }

        /// <summary>
        /// Gets or sets how far the podcast's folder has been followed: the release date of the newest entry it held exactly, or that a pass fetched into it, never later than the pass that saw it; null before any pass recorded it.
        /// </summary>
        /// <remarks>
        /// What is released after it is new. It never goes back, so an episode
        /// somebody deleted is not fetched again unasked: before 2026-10-09, deleting
        /// the newest episode lowered the bound and the next pass brought it back.
        /// Asking for it by name, or an order for the back catalogue, still brings it.
        /// </remarks>
        public DateTime? FollowedTo { get; set; }

        /// <summary>
        /// Gets or sets when the feed was last looked at for this podcast.
        /// </summary>
        public DateTime? LastFetchAt { get; set; }

        /// <summary>
        /// Gets or sets what went wrong at the last look, or null when nothing did.
        /// </summary>
        public string LastError { get; set; }

        /// <summary>
        /// Gets or sets how often the show puts out episodes, as the last look that read every one of its feeds found; null before any did.
        /// </summary>
        /// <remarks>
        /// Worked out again at every look and written only when the numbers change. A look that could not read all of the
        /// show's feeds leaves it as it was: counting one feed of two would make a show look quieter than it is. A server
        /// older than this ignores it when it reads the file, and leaves it out the next time it writes it.
        /// </remarks>
        public PodcastCadence Cadence { get; set; }

        /// <summary>
        /// Gets or sets how many of the newest episodes to keep, or 0 to keep them all.
        /// </summary>
        /// <remarks>
        /// Only episodes the fetcher downloaded itself are ever removed for it,
        /// listed in <see cref="Fetched"/>; a file somebody put in the folder is
        /// theirs, and one a listener is partway through is kept until they finish.
        /// </remarks>
        public int Keep { get; set; }

        /// <summary>
        /// Gets or sets the feed entries (by guid, or audio address when there is none) the fetcher downloaded for this podcast.
        /// </summary>
        public string[] Fetched { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the entries a pass chose and could not get, which later passes try again until they arrive or are given up on.
        /// </summary>
        public PodcastFetchMiss[] Missed { get; set; } = Array.Empty<PodcastFetchMiss>();

        /// <summary>
        /// Gets or sets where new episodes are filed, tried in order; empty to write them into the podcast's own folder.
        /// </summary>
        public PodcastRoute[] Routes { get; set; } = Array.Empty<PodcastRoute>();

        /// <summary>
        /// Gets or sets the feeds episodes are fetched from, in the order they are preferred; empty for the feed the podcast is identified by, alone.
        /// </summary>
        public PodcastFeedSource[] Feeds { get; set; } = Array.Empty<PodcastFeedSource>();

        /// <summary>
        /// Gets or sets the entries asked for by name and not yet fetched, each with where it goes.
        /// </summary>
        /// <remarks>
        /// An entry that fails is moved to <see cref="Missed"/> and tried again
        /// there, so this holds only what no pass has tried yet.
        /// </remarks>
        public PodcastWantedEntry[] Wanted { get; set; } = Array.Empty<PodcastWantedEntry>();

        /// <summary>
        /// Gets or sets a value indicating whether the podcast was sorted into folders by season and series when it was added, its routes worked out from its feed.
        /// </summary>
        public bool Organized { get; set; }

        /// <summary>
        /// Gets or sets who asked for which entries, and when; kept after the entries arrive.
        /// </summary>
        /// <remarks>
        /// An episode somebody asked for is not removed to keep the podcast to its
        /// newest few until everybody who asked for it has played it to the end;
        /// one asked for with an API key, until anyone has.
        /// </remarks>
        public PodcastAsk[] Asks { get; set; } = Array.Empty<PodcastAsk>();

        /// <summary>
        /// Gets or sets the entries held by episodes under names of their own, as an administrator said.
        /// </summary>
        /// <remarks>
        /// An entry here counts as held by its episode for as long as the episode is
        /// in the podcast's folder: it is never fetched and the feed list shows it as
        /// here. Nothing about the episode changes.
        /// </remarks>
        public PodcastHeldBy[] HeldBy { get; set; } = Array.Empty<PodcastHeldBy>();
    }
}

#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// A podcast's standing order and how far its folder has got.
    /// </summary>
    public class PodcastFetchStatus
    {
        /// <summary>
        /// Gets or sets the podcast's library item id.
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// Gets or sets the podcast's name, which is its folder's.
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets the feed's address.
        /// </summary>
        public string FeedUrl { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the podcast was created by this request rather than found.
        /// </summary>
        public bool Created { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether new entries are fetched as they come out.
        /// </summary>
        public bool Subscribed { get; set; }

        /// <summary>
        /// Gets or sets how much of the back catalogue is still to be fetched: "all", "latest:N", or empty.
        /// </summary>
        public string Backfill { get; set; }

        /// <summary>
        /// Gets or sets when the order was placed.
        /// </summary>
        public DateTime? SubscribedAt { get; set; }

        /// <summary>
        /// Gets or sets how far the podcast's folder has been followed: entries released after this are new. Null before a pass recorded it.
        /// </summary>
        public DateTime? FollowedTo { get; set; }

        /// <summary>
        /// Gets or sets when the feed was last looked at.
        /// </summary>
        public DateTime? LastFetchAt { get; set; }

        /// <summary>
        /// Gets or sets what went wrong at the last look, or null.
        /// </summary>
        public string LastError { get; set; }

        /// <summary>
        /// Gets or sets how many entries the feed lists.
        /// </summary>
        public int InFeed { get; set; }

        /// <summary>
        /// Gets or sets how many of those the folder already holds.
        /// </summary>
        public int OnDisk { get; set; }

        /// <summary>
        /// Gets or sets how many the standing order still calls for.
        /// </summary>
        public int Pending { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a fetch is running now.
        /// </summary>
        public bool Fetching { get; set; }

        /// <summary>
        /// Gets or sets how many of the newest episodes are kept, or 0 when all are.
        /// </summary>
        public int Keep { get; set; }

        /// <summary>
        /// Gets or sets how many entries an earlier pass could not get and later passes are still trying.
        /// </summary>
        public int Missed { get; set; }

        /// <summary>
        /// Gets or sets how many entries have been given up on after repeated failures. A fetch asked for by hand tries them again.
        /// </summary>
        public int GivenUp { get; set; }

        /// <summary>
        /// Gets or sets where new episodes are filed, in the order they are tried. Empty when they go into the podcast's own folder.
        /// </summary>
        public PodcastRoute[] Routes { get; set; } = Array.Empty<PodcastRoute>();

        /// <summary>
        /// Gets or sets the feeds episodes are fetched from, in the order they are preferred; addresses are never shown, only hosts.
        /// </summary>
        public PodcastFeedSummary[] Feeds { get; set; } = Array.Empty<PodcastFeedSummary>();

        /// <summary>
        /// Gets or sets how many entries asked for by name are still to be fetched.
        /// </summary>
        public int Wanted { get; set; }

        /// <summary>
        /// Gets or sets how many of the feeds' entries the podcast's routes keep out, never fetched unless asked for by name.
        /// </summary>
        public int Excluded { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the podcast was sorted into folders by season and series when it was added.
        /// </summary>
        public bool Organized { get; set; }

        /// <summary>
        /// Gets or sets the entries held by episodes under names of their own, as an administrator said.
        /// </summary>
        public PodcastHeldBy[] HeldBy { get; set; } = Array.Empty<PodcastHeldBy>();

        /// <summary>
        /// Gets or sets how many requests from listeners the order still remembers, fetched or not.
        /// </summary>
        public int Asks { get; set; }

        /// <summary>
        /// Gets or sets the account the show counts as added by, or null for nobody. Only ever given to a keyholder.
        /// </summary>
        public Guid? AddedBy { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a keyholder may change who the show counts as added by, through
        /// POST Podcasts/{id}/AddedBy. Always true from this server; a server older than that leaves it out, which is how
        /// an app tells a show added by nobody from a server that cannot say. Only ever given to a keyholder.
        /// </summary>
        public bool CanChangeAddedBy { get; set; }

        /// <summary>
        /// Gets or sets how often the show puts out episodes, as its feeds last said; null until a look at them has worked it
        /// out, or when none of its episodes has a date.
        /// </summary>
        public PodcastCadence Cadence { get; set; }
    }
}

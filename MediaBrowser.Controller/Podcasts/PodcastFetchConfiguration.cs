#nullable disable

using System;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// How podcast episodes are fetched, and the standing orders per podcast.
    /// </summary>
    /// <remarks>
    /// Kept in the server's configuration store under the key "podcasts", the way
    /// metadata options are, rather than on the items: an item can be re-created
    /// by a library rebuild, and its columns hold nothing of this shape.
    /// </remarks>
    public class PodcastFetchConfiguration
    {
        /// <summary>
        /// Gets or sets a value indicating whether every podcast with a feed follows it for new episodes unless its own order says otherwise.
        /// </summary>
        public bool FollowIdentifiedPodcasts { get; set; } = true;

        /// <summary>
        /// Gets or sets how many episodes of one podcast are downloaded at once.
        /// </summary>
        public int DownloadsAtOnce { get; set; } = 2;

        /// <summary>
        /// Gets or sets how many entries one pass fetches for one podcast at most. A longer back catalogue continues at the next pass.
        /// </summary>
        public int MostPerPass { get; set; } = 100;

        /// <summary>
        /// Gets or sets the standing orders. A podcast without one follows its feed when <see cref="FollowIdentifiedPodcasts"/> says so.
        /// </summary>
        public PodcastSubscription[] Subscriptions { get; set; } = Array.Empty<PodcastSubscription>();

        /// <summary>
        /// Gets or sets the host names a podcast fetch may reach at a private address: a feed on the home network.
        /// </summary>
        /// <remarks>
        /// Every other podcast fetch goes only to public addresses, checked as it connects, because anyone signed in
        /// may add a feed. Server configuration, so only a keyholder can change it; read at each connection.
        /// </remarks>
        public string[] PrivateHostsAllowed { get; set; } = Array.Empty<string>();
    }
}

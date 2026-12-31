using MediaBrowser.Model.Podcasts;

namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// A change to a podcast's standing order. What is left null is left as it was.
/// </summary>
public class PodcastSubscriptionUpdate
{
    /// <summary>
    /// Gets or sets whether new episodes are fetched as they come out.
    /// </summary>
    public bool? Subscribed { get; set; }

    /// <summary>
    /// Gets or sets how much of the back catalogue to fetch now: "all", "latest:N", or "new" for none.
    /// </summary>
    public string? Backfill { get; set; }

    /// <summary>
    /// Gets or sets how many of the newest episodes to keep: 0 for all of them.
    /// </summary>
    public int? Keep { get; set; }

    /// <summary>
    /// Gets or sets where new episodes are filed, tried in order: empty for the podcast's own folder, null to leave as it was.
    /// </summary>
    public PodcastRoute[]? Routes { get; set; }

    /// <summary>
    /// Gets or sets the feeds episodes are fetched from, in the order they are preferred: each with its address and a label routes can name. Empty for the podcast's own feed alone, null to leave as it was.
    /// </summary>
    public PodcastFeedSource[]? Feeds { get; set; }

    /// <summary>
    /// Gets or sets which library episode holds which feed entry under a name of its own: each entry then counts as held and is never fetched. Empty for none, null to leave as it was.
    /// </summary>
    public PodcastHeldBy[]? HeldBy { get; set; }

    /// <summary>
    /// Gets or sets whether the show's trailers and announcements are kept out: true puts the two routes that keep them out
    /// first, false takes them out, null leaves them as they were. Applied after <see cref="Routes"/>. The person who added the
    /// show may change it, as they may change following.
    /// </summary>
    public bool? SkipTrailers { get; set; }
}

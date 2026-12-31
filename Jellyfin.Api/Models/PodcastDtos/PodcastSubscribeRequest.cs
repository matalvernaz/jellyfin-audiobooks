using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// An order for a podcast: its feed, what to call it, and how much of it to fetch.
/// </summary>
public class PodcastSubscribeRequest
{
    /// <summary>
    /// Gets or sets the feed's address.
    /// </summary>
    [Required]
    public string FeedUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the podcast's name, which becomes its folder's; the feed's title when empty.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets how much of the back catalogue to fetch first: "all", "latest:N", "first:N", or empty for new episodes
    /// only. Left out, a show starts as podcast players start one: with its latest episode, or a serial show with its
    /// first. A keyholder's choice; a listener who sends it is refused.
    /// </summary>
    public string? Backfill { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a podcast new to the library is sorted into folders by season and series as its episodes arrive.
    /// </summary>
    /// <remarks>Only a podcast whose folder holds no episodes yet is sorted; one already here keeps its own folders. A keyholder's
    /// choice, on when left out, as a listener's always is; a listener who sends it is refused.</remarks>
    public bool? Organize { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the show's trailers and announcements are kept out: never fetched, and not
    /// listed for anyone but a keyholder. Anyone may choose; left out, they are kept out.
    /// </summary>
    public bool? SkipTrailers { get; set; }
}

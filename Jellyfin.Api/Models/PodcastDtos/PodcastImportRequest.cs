namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// An OPML file to import, and the order every show new to the library gets.
/// </summary>
public class PodcastImportRequest
{
    /// <summary>
    /// Gets or sets the file's text.
    /// </summary>
    public string? Opml { get; set; }

    /// <summary>
    /// Gets or sets how much of each new show's back catalogue to fetch first: "all", "latest:N", "first:N", or empty for
    /// new entries only. Left out, each show starts with its latest episode, or a serial show with its first. A keyholder's
    /// choice; a listener who sends it is refused.
    /// </summary>
    public string? Backfill { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether each show new to the library is sorted into folders by season and series. Defaults to
    /// true. A keyholder's choice; a listener who sends it is refused.
    /// </summary>
    public bool? Organize { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether each show new to the library keeps its trailers and announcements out: never
    /// fetched, and not listed for anyone but a keyholder. Anyone may choose; left out, they are kept out.
    /// </summary>
    public bool? SkipTrailers { get; set; }
}

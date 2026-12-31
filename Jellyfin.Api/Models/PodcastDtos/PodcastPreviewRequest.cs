using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// A feed to read before anyone adds it.
/// </summary>
/// <remarks>
/// The address travels in the body rather than the query string: a donor feed's address is a password, and a request's
/// address is written to the proxy's access log and the server's own.
/// </remarks>
public class PodcastPreviewRequest
{
    /// <summary>
    /// Gets or sets the feed's address.
    /// </summary>
    [Required]
    public string FeedUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the add being previewed keeps the show's trailers and announcements out; left
    /// out, it does. The preview's first download is the one that add would make.
    /// </summary>
    public bool? SkipTrailers { get; set; }
}

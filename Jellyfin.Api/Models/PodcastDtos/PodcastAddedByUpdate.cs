using System;

namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// Who a show is to count as added by, as a keyholder says.
/// </summary>
/// <remarks>
/// The person who added a show may stop following it and remove it, as a keyholder may, so handing a show to somebody
/// hands them that.
/// </remarks>
public class PodcastAddedByUpdate
{
    /// <summary>
    /// Gets or sets the account the show is to count as added by, or null for nobody: then only a keyholder may stop
    /// following it or remove it.
    /// </summary>
    public Guid? UserId { get; set; }
}

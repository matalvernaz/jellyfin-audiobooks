using System;
using MediaBrowser.Model.Conversions;

namespace Jellyfin.Api.Models.ConversionDtos;

/// <summary>
/// A request for a smaller copy of one version of a film or episode.
/// </summary>
public class ConversionRequest
{
    /// <summary>
    /// Gets or sets the film or episode.
    /// </summary>
    public Guid? ItemId { get; set; }

    /// <summary>
    /// Gets or sets the version (a media source id of the item).
    /// </summary>
    public string? MediaSourceId { get; set; }

    /// <summary>
    /// Gets or sets how small: Smaller or Smallest.
    /// </summary>
    public ConversionProfile? Profile { get; set; }

    /// <summary>
    /// Gets or sets the asking device's push token, in hexadecimal, so it is woken by a silent notification when the copy
    /// is ready; it must be a device registered for notifications by the same user. Optional: without it the app asks
    /// again while it is open. In the body, never the address, which access logs write down.
    /// </summary>
    public string? PushToken { get; set; }
}

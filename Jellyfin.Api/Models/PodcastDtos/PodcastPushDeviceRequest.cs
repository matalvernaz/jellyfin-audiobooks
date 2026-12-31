namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// A device asking to be told about new podcast episodes.
/// </summary>
public class PodcastPushDeviceRequest
{
    /// <summary>
    /// Gets or sets the device's push token, in hexadecimal.
    /// </summary>
    public string? Token { get; set; }

    /// <summary>
    /// Gets or sets "production" (TestFlight, App Store) or "sandbox" (a debug install).
    /// </summary>
    public string? Environment { get; set; }

    /// <summary>
    /// Gets or sets what the device calls itself.
    /// </summary>
    public string? DeviceName { get; set; }
}

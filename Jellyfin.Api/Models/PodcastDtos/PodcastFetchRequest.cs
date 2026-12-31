using MediaBrowser.Model.Podcasts;

namespace Jellyfin.Api.Models.PodcastDtos;

/// <summary>
/// A fetch asked for by hand: optionally, particular entries and where each goes.
/// </summary>
public class PodcastFetchRequest
{
    /// <summary>
    /// Gets or sets entries to fetch whatever the podcast's order says, each by its id and optionally with its folder and name; null or empty for the podcast's due episodes only.
    /// </summary>
    public PodcastWantedEntry[]? Entries { get; set; }
}

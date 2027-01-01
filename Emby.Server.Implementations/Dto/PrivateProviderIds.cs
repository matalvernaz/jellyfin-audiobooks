using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Providers.Podcasts;

namespace Emby.Server.Implementations.Dto;

/// <summary>
/// The provider ids that are addresses rather than names: a podcast's feed, and an episode's entry in it.
/// </summary>
/// <remarks>
/// A feed somebody pays for has the payment in its address, so the address works like a password, and only an
/// administrator is told it. An entry without an id of its own is known by its audio's address, which is the same kind
/// of secret. Everyone is still told that the id is there: an app reads that as "this podcast has a feed".
/// </remarks>
internal static class PrivateProviderIds
{
    /// <summary>
    /// What stands in for an address the caller is not told. Never empty, which would read as having none.
    /// </summary>
    internal const string StandIn = "private";

    private static readonly string[] _keys = [Podcast.FeedProviderId, PodcastEpisodeFeedProvider.EpisodeProviderKey];

    /// <summary>
    /// An item's provider ids with the addresses taken out.
    /// </summary>
    /// <param name="providerIds">The item's own ids, which are left as they are.</param>
    /// <returns>The same dictionary when it holds no address, or else a copy.</returns>
    internal static Dictionary<string, string>? WithoutAddresses(Dictionary<string, string>? providerIds)
    {
        if (providerIds is null)
        {
            return null;
        }

        var told = providerIds;
        foreach (var key in _keys)
        {
            if (!providerIds.TryGetValue(key, out var address) || string.IsNullOrEmpty(address))
            {
                continue;
            }

            if (ReferenceEquals(told, providerIds))
            {
                told = new Dictionary<string, string>(providerIds, providerIds.Comparer);
            }

            told[key] = StandIn;
        }

        return told;
    }
}

namespace MediaBrowser.Controller.Providers
{
    /// <summary>
    /// What a podcast is looked up by: its name, and where one is already known, its feed.
    /// </summary>
    /// <remarks>
    /// Nothing beyond <see cref="ItemLookupInfo"/> yet. Its own type so that a
    /// provider can say it answers for podcasts and nothing else: the metadata
    /// service is chosen by the pair of item type and lookup type, and a
    /// podcast sharing <see cref="ItemLookupInfo"/> with plain folders would be
    /// refreshed by the folder service, which knows no remote providers.
    /// </remarks>
    public class PodcastInfo : ItemLookupInfo
    {
    }
}

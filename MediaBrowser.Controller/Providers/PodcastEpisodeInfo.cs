#nullable disable

#pragma warning disable CS1591

namespace MediaBrowser.Controller.Providers
{
    /// <summary>
    /// What a podcast episode's file and its podcast tell a provider looking the episode up.
    /// </summary>
    /// <remarks>
    /// A <see cref="SongInfo"/> with the two facts a feed lookup needs and a song never
    /// has: which podcast the file belongs to, and where that podcast's feed is. Both
    /// come from the parent folder's item, so a provider given this never queries the
    /// library, and a provider given a plain <see cref="SongInfo"/> knows the file is
    /// not an episode at all.
    /// </remarks>
    public class PodcastEpisodeInfo : SongInfo
    {
        /// <summary>
        /// Gets or sets the podcast's name as the library shows it, which is its folder's name.
        /// </summary>
        public string PodcastName { get; set; }

        /// <summary>
        /// Gets or sets the podcast's feed address, or null while the podcast is unidentified.
        /// </summary>
        public string FeedUrl { get; set; }
    }
}

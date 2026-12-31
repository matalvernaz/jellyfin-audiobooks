#nullable disable

using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Everything the server keeps for new-episode notifications: the devices, and who wants to hear about which show.
    /// </summary>
    /// <remarks>
    /// Saved as podcastpush.xml beside the podcast orders, and deliberately not as a
    /// named configuration: any signed-in user can read a named configuration, and
    /// this lists every household device and what each person listens to.
    /// </remarks>
    public class PodcastPushState
    {
        /// <summary>
        /// Gets or sets the registered devices, one per push token.
        /// </summary>
        public PodcastPushDevice[] Devices { get; set; } = Array.Empty<PodcastPushDevice>();

        /// <summary>
        /// Gets or sets the shows each user asked to be told about.
        /// </summary>
        public PodcastPushShow[] Shows { get; set; } = Array.Empty<PodcastPushShow>();
    }
}

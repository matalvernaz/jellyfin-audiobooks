#nullable disable

using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One device that can be told about new episodes, and whose it is.
    /// </summary>
    public class PodcastPushDevice
    {
        /// <summary>
        /// Gets or sets the device's push token, lower-case hexadecimal.
        /// </summary>
        public string Token { get; set; }

        /// <summary>
        /// Gets or sets "production" or "sandbox", which says which Apple host takes its notifications.
        /// </summary>
        public string Environment { get; set; }

        /// <summary>
        /// Gets or sets what the device calls itself.
        /// </summary>
        public string DeviceName { get; set; }

        /// <summary>
        /// Gets or sets the user signed in on it.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// Gets or sets when it was first registered.
        /// </summary>
        public DateTime RegisteredAt { get; set; }

        /// <summary>
        /// Gets or sets when it last registered (the app does at every launch and sign-in).
        /// </summary>
        public DateTime LastSeenAt { get; set; }
    }
}

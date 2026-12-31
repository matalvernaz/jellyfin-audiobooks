using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// What a test notification to a user's own devices came to.
    /// </summary>
    public class PodcastPushTestResult
    {
        /// <summary>
        /// Gets or sets how many devices Apple accepted it for.
        /// </summary>
        public int Sent { get; set; }

        /// <summary>
        /// Gets or sets how many devices it could not be sent to this time (the device is kept).
        /// </summary>
        public int Failed { get; set; }

        /// <summary>
        /// Gets or sets how many devices were dropped because Apple said their token is no longer good.
        /// </summary>
        public int Dropped { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the server can send notifications at all: its key is set up and read.
        /// </summary>
        public bool SetUp { get; set; }

        /// <summary>
        /// Gets or sets why the server cannot send notifications, in a sentence; null when it can.
        /// </summary>
        public string? Problem { get; set; }

        /// <summary>
        /// Gets or sets what each failed or dropped device came to, as Apple put it, each named by the end of its token.
        /// </summary>
        public string[] Failures { get; set; } = Array.Empty<string>();
    }
}

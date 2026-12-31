using System;
using System.IO;

namespace MediaBrowser.Controller.Podcasts
{
    /// <summary>
    /// The new-episode notification settings cannot be read or saved, so nothing about them is changed or sent until
    /// they can be.
    /// </summary>
    public sealed class PodcastPushUnavailableException : IOException
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastPushUnavailableException"/> class.
        /// </summary>
        public PodcastPushUnavailableException()
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastPushUnavailableException"/> class.
        /// </summary>
        /// <param name="message">What to tell the caller.</param>
        public PodcastPushUnavailableException(string message)
            : base(message)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastPushUnavailableException"/> class.
        /// </summary>
        /// <param name="message">What to tell the caller.</param>
        /// <param name="innerException">What went wrong underneath.</param>
        public PodcastPushUnavailableException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}

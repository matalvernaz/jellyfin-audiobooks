using System;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// One user's hold on a smaller copy: they asked for it and their phone has not let go of it yet.
    /// </summary>
    public sealed class ConversionHold
    {
        /// <summary>
        /// Gets or sets the user.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// Gets or sets the push token of the device that asked last, to wake it when the copy is ready; null for none.
        /// </summary>
        public string? PushToken { get; set; }

        /// <summary>
        /// Gets or sets when the user first asked for this copy: their place in the queue.
        /// </summary>
        public DateTime AskedAt { get; set; }

        /// <summary>
        /// Gets or sets when the user's phone last fetched all of it; null until it has.
        /// </summary>
        public DateTime? FetchedAt { get; set; }
    }
}

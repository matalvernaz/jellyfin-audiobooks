using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Apple's answer to one notification.
    /// </summary>
    public sealed class ApnsResult
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ApnsResult"/> class.
        /// </summary>
        /// <param name="outcome">What became of it.</param>
        /// <param name="status">The HTTP status Apple answered, or null when there was no answer.</param>
        /// <param name="reason">Apple's reason, or what went wrong on the way; null when it was sent.</param>
        /// <param name="invalidSince">When Apple says the token stopped being good, from a 410's timestamp; otherwise null.</param>
        public ApnsResult(ApnsOutcome outcome, int? status, string? reason, DateTime? invalidSince = null)
        {
            Outcome = outcome;
            Status = status;
            Reason = reason;
            InvalidSince = invalidSince;
        }

        /// <summary>
        /// Gets what became of it.
        /// </summary>
        public ApnsOutcome Outcome { get; }

        /// <summary>
        /// Gets the HTTP status Apple answered, or null when there was no answer.
        /// </summary>
        public int? Status { get; }

        /// <summary>
        /// Gets Apple's reason, or what went wrong on the way; null when it was sent.
        /// </summary>
        public string? Reason { get; }

        /// <summary>
        /// Gets when Apple says the device's token stopped being good (a 410's timestamp), or null.
        /// </summary>
        public DateTime? InvalidSince { get; }
    }
}

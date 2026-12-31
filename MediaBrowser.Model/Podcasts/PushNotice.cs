using System.Collections.Generic;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// A notification another service on this server asks to have put on one user's devices, in its own words.
    /// </summary>
    /// <remarks>
    /// Nextup sends these to tell somebody what became of something they asked it for. The server only delivers: who
    /// wants to hear what is the sending service's to decide.
    /// </remarks>
    public class PushNotice
    {
        /// <summary>
        /// Gets or sets the notification's title, at most 120 characters.
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the notification's text, at most 600 characters.
        /// </summary>
        public string Body { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets what kind of notice this is, so the app knows what a tap opens: lower-case letters and dashes, at most 32.
        /// </summary>
        public string Kind { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets what the device groups it under; the kind when absent. At most 64 characters.
        /// </summary>
        public string? ThreadId { get; set; }

        /// <summary>
        /// Gets or sets what else the app is told, as text: at most 8 pairs, keys of letters only.
        /// </summary>
        public IReadOnlyDictionary<string, string>? Data { get; set; }
    }
}

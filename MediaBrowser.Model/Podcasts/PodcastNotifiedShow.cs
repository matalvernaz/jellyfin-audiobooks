using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// A show a listener is told about, by name, for the app's list of notification switches.
    /// </summary>
    public class PodcastNotifiedShow
    {
        /// <summary>
        /// Gets or sets the podcast's item id.
        /// </summary>
        public Guid Id { get; set; }

        /// <summary>
        /// Gets or sets the podcast's name, as the library has it.
        /// </summary>
        public string Name { get; set; } = string.Empty;
    }
}

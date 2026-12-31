namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// Whether a listener is told about a show's new episodes.
    /// </summary>
    public class PodcastPushNotify
    {
        /// <summary>
        /// Gets or sets a value indicating whether the listener is told about the show's new episodes.
        /// </summary>
        public bool Notify { get; set; }
    }
}

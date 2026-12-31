namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// What one notice to a user's devices came to.
    /// </summary>
    public class PushNoticeResult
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
    }
}

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What became of one notification to one device.
    /// </summary>
    public enum ApnsOutcome
    {
        /// <summary>
        /// Apple accepted it.
        /// </summary>
        Sent,

        /// <summary>
        /// It did not go this time (a timeout, Apple busy, the server's own key refused); the device is kept.
        /// </summary>
        Failed,

        /// <summary>
        /// Apple says the device's token is no good any more (410, or BadDeviceToken / DeviceTokenNotForTopic); the device is dropped.
        /// </summary>
        Dropped,
    }
}

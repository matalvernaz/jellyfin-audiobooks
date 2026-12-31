namespace MediaBrowser.Common.Net
{
    /// <summary>
    /// Registered http client names.
    /// </summary>
    public static class NamedClient
    {
        /// <summary>
        /// Gets the value for the default named http client which implements happy eyeballs.
        /// </summary>
        public const string Default = nameof(Default);

        /// <summary>
        /// Gets the value for the MusicBrainz named http client.
        /// </summary>
        public const string MusicBrainz = nameof(MusicBrainz);

        /// <summary>
        /// Gets the value for the DLNA named http client.
        /// </summary>
        public const string Dlna = nameof(Dlna);

        /// <summary>
        /// Non happy eyeballs implementation.
        /// </summary>
        public const string DirectIp = nameof(DirectIp);

        /// <summary>
        /// Gets the value for the podcast named http client, which connects only to public addresses.
        /// </summary>
        public const string Podcasts = nameof(Podcasts);

        /// <summary>
        /// Gets the value for the Apple push named http client, which logs no request: a request's address carries
        /// the device's push token.
        /// </summary>
        public const string Apns = nameof(Apns);
    }
}

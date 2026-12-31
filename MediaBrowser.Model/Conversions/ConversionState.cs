namespace MediaBrowser.Model.Conversions
{
    /// <summary>
    /// Where a smaller copy has got to.
    /// </summary>
    public enum ConversionState
    {
        /// <summary>
        /// Waiting for its turn: the server makes one copy at a time.
        /// </summary>
        Queued,

        /// <summary>
        /// Being made now.
        /// </summary>
        Converting,

        /// <summary>
        /// Made, and ready to fetch.
        /// </summary>
        Ready,

        /// <summary>
        /// Not made; the reason says why.
        /// </summary>
        Failed,
    }
}

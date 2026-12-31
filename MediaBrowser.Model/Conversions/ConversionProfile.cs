namespace MediaBrowser.Model.Conversions
{
    /// <summary>
    /// How small a smaller copy of a film or an episode is made.
    /// </summary>
    public enum ConversionProfile
    {
        /// <summary>
        /// 720p, about 2.5 megabits a second of video: about 1.2 gigabytes an hour.
        /// </summary>
        Smaller,

        /// <summary>
        /// 480p, about 1 megabit a second of video: about half a gigabyte an hour.
        /// </summary>
        Smallest,
    }
}

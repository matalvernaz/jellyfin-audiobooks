namespace MediaBrowser.Model.Conversions
{
    /// <summary>
    /// One size of smaller copy this server makes, with the numbers an app needs to say what it costs before asking.
    /// </summary>
    public class ConversionProfileInfo
    {
        /// <summary>
        /// Gets or sets the profile.
        /// </summary>
        public ConversionProfile Profile { get; set; }

        /// <summary>
        /// Gets or sets the tallest picture it makes, in lines (a smaller source is never made bigger).
        /// </summary>
        public int MaxHeight { get; set; }

        /// <summary>
        /// Gets or sets the widest picture it makes, in pixels.
        /// </summary>
        public int MaxWidth { get; set; }

        /// <summary>
        /// Gets or sets the video's bitrate, in bits a second.
        /// </summary>
        public int VideoBitrate { get; set; }

        /// <summary>
        /// Gets or sets one stereo track's bitrate, in bits a second; every audio track is kept.
        /// </summary>
        public int StereoAudioBitrate { get; set; }

        /// <summary>
        /// Gets or sets about how many bytes an hour of a film with one stereo track comes to.
        /// </summary>
        public long BytesPerHour { get; set; }
    }
}

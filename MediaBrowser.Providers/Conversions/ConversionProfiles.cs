using System;
using System.Collections.Generic;
using MediaBrowser.Model.Conversions;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// The numbers behind each size of smaller copy: the picture's box, the video's bitrate, and each audio track's
    /// channels and bitrate.
    /// </summary>
    /// <remarks>
    /// Smaller is 720p at 2.5 megabits a second of video, Smallest 480p at 1 megabit (the sync plan of 2026-11-03).
    /// Stereo stays stereo at both; 5.1 is kept at Smaller (anything wider comes down to 5.1) and comes down to stereo
    /// at Smallest. A mono track stays mono.
    /// </remarks>
    public static class ConversionProfiles
    {
        /// <summary>
        /// The most channels a Smaller copy keeps: 5.1.
        /// </summary>
        public const int SurroundChannels = 6;

        /// <summary>
        /// How much bigger than the profile's own bitrate a source track may be and still be copied as it is rather than
        /// converted: converting a track that is already about the right size would only lose quality.
        /// </summary>
        public const double CopyAllowance = 1.25;

        /// <summary>
        /// Gets the profiles in the order an app offers them.
        /// </summary>
        public static IReadOnlyList<ConversionProfile> All { get; } = new[] { ConversionProfile.Smaller, ConversionProfile.Smallest };

        /// <summary>
        /// The widest picture a profile makes.
        /// </summary>
        /// <param name="profile">The profile.</param>
        /// <returns>The width in pixels.</returns>
        public static int MaxWidth(ConversionProfile profile) => profile == ConversionProfile.Smallest ? 854 : 1280;

        /// <summary>
        /// The tallest picture a profile makes.
        /// </summary>
        /// <param name="profile">The profile.</param>
        /// <returns>The height in lines.</returns>
        public static int MaxHeight(ConversionProfile profile) => profile == ConversionProfile.Smallest ? 480 : 720;

        /// <summary>
        /// The video's bitrate.
        /// </summary>
        /// <param name="profile">The profile.</param>
        /// <returns>Bits a second.</returns>
        public static int VideoBitrate(ConversionProfile profile) => profile == ConversionProfile.Smallest ? 1_000_000 : 2_500_000;

        /// <summary>
        /// How many channels an audio track keeps.
        /// </summary>
        /// <param name="profile">The profile.</param>
        /// <param name="sourceChannels">The source track's channels, or null when unknown (read as stereo).</param>
        /// <returns>The channels of the converted track.</returns>
        public static int Channels(ConversionProfile profile, int? sourceChannels)
        {
            var source = sourceChannels is > 0 ? sourceChannels.Value : 2;
            var most = profile == ConversionProfile.Smallest ? 2 : SurroundChannels;
            return Math.Min(source, most);
        }

        /// <summary>
        /// An audio track's bitrate once converted.
        /// </summary>
        /// <param name="profile">The profile.</param>
        /// <param name="channels">The converted track's channels.</param>
        /// <returns>Bits a second.</returns>
        public static int AudioBitrate(ConversionProfile profile, int channels)
        {
            if (profile == ConversionProfile.Smallest)
            {
                return channels <= 1 ? 48_000 : 96_000;
            }

            if (channels <= 1)
            {
                return 64_000;
            }

            return channels <= 2 ? 128_000 : 320_000;
        }

        /// <summary>
        /// What a profile is, with the numbers an app says before asking for one.
        /// </summary>
        /// <param name="profile">The profile.</param>
        /// <returns>The profile's numbers.</returns>
        public static ConversionProfileInfo Info(ConversionProfile profile)
        {
            var stereo = AudioBitrate(profile, 2);
            var video = VideoBitrate(profile);
            return new ConversionProfileInfo
            {
                Profile = profile,
                MaxWidth = MaxWidth(profile),
                MaxHeight = MaxHeight(profile),
                VideoBitrate = video,
                StereoAudioBitrate = stereo,
                BytesPerHour = (long)(video + stereo) * 3600 / 8,
            };
        }
    }
}

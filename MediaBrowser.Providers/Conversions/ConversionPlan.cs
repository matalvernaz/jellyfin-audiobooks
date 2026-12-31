using System.Collections.Generic;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// The ffmpeg command for one smaller copy, and what it decided, for the log and the tests.
    /// </summary>
    public sealed class ConversionPlan
    {
        /// <summary>
        /// Gets the arguments, one per element, never joined into a command line (no quoting to get wrong).
        /// </summary>
        public required IReadOnlyList<string> Arguments { get; init; }

        /// <summary>
        /// Gets the source indexes of the tracks kept, in the copy's order.
        /// </summary>
        public required IReadOnlyList<int> Kept { get; init; }

        /// <summary>
        /// Gets the tracks left out, each with why, for the log.
        /// </summary>
        public required IReadOnlyList<string> LeftOut { get; init; }

        /// <summary>
        /// Gets a value indicating whether the picture is copied as it is (already within the profile).
        /// </summary>
        public bool VideoCopied { get; init; }

        /// <summary>
        /// Gets a value indicating whether the picture is decoded in hardware.
        /// </summary>
        public bool HardwareDecoded { get; init; }

        /// <summary>
        /// Gets a value indicating whether HDR is tone-mapped to SDR.
        /// </summary>
        public bool Tonemapped { get; init; }

        /// <summary>
        /// Gets the picture's width in the copy, when known.
        /// </summary>
        public int? Width { get; init; }

        /// <summary>
        /// Gets the picture's height in the copy, when known.
        /// </summary>
        public int? Height { get; init; }

        /// <summary>
        /// Gets the copy's bitrate, every kept track together, in bits a second.
        /// </summary>
        public long Bitrate { get; init; }
    }
}

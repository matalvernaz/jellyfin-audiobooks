using System;
using System.Collections.Generic;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Everything the argument builder needs to know about one smaller copy: the source file as ffprobe read it just
    /// before, the profile, where the copy goes, and the server's own encoding settings.
    /// </summary>
    public sealed class ConversionInput
    {
        /// <summary>
        /// Gets the source file.
        /// </summary>
        public required string SourcePath { get; init; }

        /// <summary>
        /// Gets the file the copy is written to (the unfinished name, renamed when done).
        /// </summary>
        public required string OutputPath { get; init; }

        /// <summary>
        /// Gets how small.
        /// </summary>
        public required ConversionProfile Profile { get; init; }

        /// <summary>
        /// Gets the source's tracks, as probing the file gave them (their indexes are ffprobe's).
        /// </summary>
        public required IReadOnlyList<MediaStream> Streams { get; init; }

        /// <summary>
        /// Gets the source's attachments (fonts for styled subtitles, cover pictures), as probing gave them.
        /// </summary>
        public IReadOnlyList<MediaAttachment> Attachments { get; init; } = Array.Empty<MediaAttachment>();

        /// <summary>
        /// Gets the codecs the server decodes in hardware (its encoding settings), lower case.
        /// </summary>
        public IReadOnlyCollection<string> HardwareDecodingCodecs { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the whole source file's bitrate in bits a second, or null when probing could not tell. It sets how fast the
        /// source may be read (<see cref="ConversionArguments.ReadLimitBytesPerSecond"/>).
        /// </summary>
        public long? SourceBitrate { get; init; }

        /// <summary>
        /// Gets the tone-mapping algorithm the server's live streams use.
        /// </summary>
        public string TonemapAlgorithm { get; init; } = "bt2390";

        /// <summary>
        /// Gets the tone-mapping peak the server's live streams use.
        /// </summary>
        public double TonemapPeak { get; init; } = 100;

        /// <summary>
        /// Gets the tone-mapping desaturation the server's live streams use.
        /// </summary>
        public double TonemapDesat { get; init; }

        /// <summary>
        /// Gets the volume boost the server's live streams give audio brought down to stereo (1 for none).
        /// </summary>
        public double DownmixBoost { get; init; } = 1;
    }
}

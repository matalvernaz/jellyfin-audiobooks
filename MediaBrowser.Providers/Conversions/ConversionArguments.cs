using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Builds the ffmpeg arguments for a smaller copy from what probing the source found. Nothing here runs anything, so
    /// every decision can be tested on its own.
    /// </summary>
    /// <remarks>
    /// The picture is made with the Rockchip hardware encoder (h264_rkmpp; hevc_rkmpp is not used, it has failed to start
    /// on this box) and decoded and scaled in hardware as the server's live streams are, the same filters the live logs
    /// show working: HDR goes through OpenCL tone-mapping to SDR. Every audio track is kept and made AAC, keeping its
    /// language and title (the title is what tells EchoFin a track is audio description) and its dispositions, the
    /// visually impaired flag among them. Text subtitles stay text, picture subtitles stay pictures, nothing is burned
    /// in. Chapters, the file's own tags and attachments (fonts) come across. The mkvmerge statistics tags do not: they
    /// describe the source's tracks, not the copy's.
    /// </remarks>
    public static partial class ConversionArguments
    {
        /// <summary>
        /// The video encoder: Rockchip's hardware H.264.
        /// </summary>
        public const string VideoEncoder = "h264_rkmpp";

        /// <summary>
        /// The audio encoder.
        /// </summary>
        public const string AudioEncoder = "libfdk_aac";

        /// <summary>
        /// How fast a copy may read its source, in bytes a second. The sources are on the NAS, behind the one gigabit link
        /// every live stream also uses, and the idle I/O class ffmpeg is started in does nothing there (the files are on
        /// NFS), so a hardware remux would read as fast as the NAS answers. This holds it to about a fifth of the link.
        /// </summary>
        public const long ReadLimitBytesPerSecond = 25_000_000;

        /// <summary>
        /// ffmpeg's -readrate_catchup for every capped read: far above any rate it is given. See the read in Build.
        /// </summary>
        public const string ReadCatchup = "1000";

        private static readonly string[] _copiedSubtitles = { "subrip", "srt", "ass", "ssa", "webvtt", "text", "pgssub", "dvdsub", "dvbsub" };

        private static readonly string[] _eightBitFormats = { "yuv420p", "yuvj420p" };

        private static readonly string[] _tenBitHardwareCodecs = { "hevc", "vp9", "av1" };

        private static readonly string[] _eightBitHardwareCodecs = { "h264", "hevc", "vp9", "av1", "mpeg2video", "mpeg4" };

        /// <summary>
        /// The arguments for one copy.
        /// </summary>
        /// <param name="input">The source, the profile, where it goes and the server's settings.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="ArgumentException">The source has no picture to make smaller.</exception>
        public static ConversionPlan Build(ConversionInput input)
        {
            ArgumentNullException.ThrowIfNull(input);

            var video = ChooseVideo(input.Streams) ?? throw new ArgumentException("The file has no picture to make smaller.", nameof(input));
            var profile = input.Profile;
            var copyVideo = CanCopyVideo(video, profile);
            var (width, height) = copyVideo ? (video.Width, video.Height) : Fit(video.Width, video.Height, profile);
            var scaling = !copyVideo && width is not null && (width != video.Width || height != video.Height);
            var hdr = !copyVideo && IsHdr(video);
            var hardware = !copyVideo && CanDecodeInHardware(video, input.HardwareDecodingCodecs);

            var arguments = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "warning", "-nostats", "-progress", "pipe:1" };
            arguments.AddRange(new[] { "-analyzeduration", "200M", "-probesize", "1G" });

            // The devices and the decoder, as the server's live streams set them up.
            if (!copyVideo)
            {
                arguments.AddRange(new[] { "-init_hw_device", "rkmpp=rk" });
                if (hardware)
                {
                    arguments.AddRange(new[] { "-hwaccel", "rkmpp", "-hwaccel_output_format", "drm_prime", "-noautorotate" });
                    if (Is(video.Codec, "h264") || Is(video.Codec, "hevc"))
                    {
                        arguments.AddRange(new[] { "-afbc", "rga" });
                    }
                }
                else if (hdr)
                {
                    arguments.AddRange(new[] { "-init_hw_device", "opencl=ocl@rk", "-filter_hw_device", "ocl" });
                }
            }

            // Read no faster than the limit allows: see ReadLimitBytesPerSecond. With its own catch-up rate, this ffmpeg
            // (8.1.3-Jellyfin) does not hold a rate above about 4: measured on the live server over 40 s of a 6 Mbit/s
            // episode, -readrate 16 read at 4.5 times real time and 32 at 1.3, and a catch-up of twice the rate brought
            // even 3.3 down to 1.8. A catch-up it never reaches keeps the rate it is given (3.3 read at 3.8 to 4.2, 8 at
            // 8.4 to 11, 32 at 21): any lag is made up at once instead of starting a slower schedule.
            if (ReadRate(input.SourceBitrate) is { } readRate)
            {
                arguments.AddRange(new[] { "-readrate", readRate.ToString("0.###", CultureInfo.InvariantCulture), "-readrate_catchup", ReadCatchup });
            }

            arguments.AddRange(new[] { "-i", "file:" + input.SourcePath });

            // Which tracks, in the source's own order, and the file's tags and chapters.
            var kept = new List<int>();
            var leftOut = new List<string>();
            var perStream = new List<string>();
            long bitrate = 0;
            var attachmentIndexes = input.Attachments
                .Select(attachment => attachment.Index)
                .Where(index => !input.Streams.Any(stream => stream.Index == index))
                .ToHashSet();
            var order = input.Streams.Select(stream => stream.Index).Concat(attachmentIndexes).Distinct().Order().ToList();
            foreach (var index in order)
            {
                var output = kept.Count.ToString(CultureInfo.InvariantCulture);
                if (attachmentIndexes.Contains(index))
                {
                    // An attachment needs its file name and type, which are its tags: those are copied as they are.
                    kept.Add(index);
                    perStream.AddRange(new[] { "-c:" + output, "copy", "-map_metadata:s:" + output, "0:s:" + index.ToString(CultureInfo.InvariantCulture) });
                    continue;
                }

                var stream = input.Streams.First(candidate => candidate.Index == index);
                int? channels = null;
                switch (stream.Type)
                {
                    case MediaStreamType.Video when ReferenceEquals(stream, video):
                        kept.Add(index);
                        perStream.AddRange(VideoOptions(output, copyVideo, profile, video, width, height, scaling, hdr, hardware, input));

                        // ffmpeg marks the first track of each kind as default when the source marks none of that kind,
                        // unless a disposition is named by hand: naming one here (taking away a flag a picture never has)
                        // keeps every track's flags exactly as the source has them.
                        perStream.AddRange(new[] { "-disposition:" + output, "-attached_pic" });
                        bitrate += copyVideo ? video.BitRate ?? 0 : ConversionProfiles.VideoBitrate(profile);
                        break;
                    case MediaStreamType.Audio:
                        kept.Add(index);
                        var (audioOptions, audioBitrate, audioChannels) = AudioOptions(output, stream, profile, input.DownmixBoost);
                        perStream.AddRange(audioOptions);
                        bitrate += audioBitrate;
                        channels = audioChannels;
                        break;
                    case MediaStreamType.Subtitle when SubtitleCodec(stream) is { } codec:
                        kept.Add(index);
                        perStream.AddRange(new[] { "-c:" + output, codec });
                        break;
                    case MediaStreamType.Subtitle:
                        leftOut.Add(Describe(stream) + ": a subtitle kind a Matroska file cannot carry");
                        continue;
                    case MediaStreamType.Video:
                        leftOut.Add(Describe(stream) + ": a second picture");
                        continue;
                    default:
                        leftOut.Add(Describe(stream) + ": not a picture, sound or subtitle track");
                        continue;
                }

                perStream.AddRange(Tags(output, stream, channels));
            }

            foreach (var index in kept)
            {
                arguments.AddRange(new[] { "-map", "0:" + index.ToString(CultureInfo.InvariantCulture) });
            }

            // Each track's tags are set by hand below (language and title), so nothing of the source's track statistics is
            // copied: an empty mapping turns the automatic copy of every track's tags off. The file's tags and chapters
            // come across as they are.
            arguments.AddRange(new[] { "-map_metadata", "0", "-map_metadata:s:0", "-1", "-map_chapters", "0" });
            arguments.AddRange(perStream);

            // A track the source did not mark as default stays that way: Matroska would otherwise mark the first of each
            // kind, and a player would show subtitles nobody asked for.
            arguments.AddRange(new[] { "-default_mode", "passthrough", "-max_muxing_queue_size", "4096" });

            // A real file, so the muxer goes back and writes the cues: the copy seeks properly.
            arguments.AddRange(new[] { "-f", "matroska", "file:" + input.OutputPath });

            return new ConversionPlan
            {
                Arguments = arguments,
                Kept = kept,
                LeftOut = leftOut,
                VideoCopied = copyVideo,
                HardwareDecoded = hardware,
                Tonemapped = hdr,
                Width = width,
                Height = height,
                Bitrate = bitrate,
            };
        }

        /// <summary>
        /// The picture's size in a profile's box, keeping its shape, never bigger than the source, in even numbers.
        /// </summary>
        /// <param name="width">The source's width, or null when unknown.</param>
        /// <param name="height">The source's height, or null when unknown.</param>
        /// <param name="profile">The profile.</param>
        /// <returns>The copy's width and height, or nulls when the source's are unknown.</returns>
        public static (int? Width, int? Height) Fit(int? width, int? height, ConversionProfile profile)
        {
            if (width is not > 0 || height is not > 0)
            {
                return (null, null);
            }

            var widthScale = (double)ConversionProfiles.MaxWidth(profile) / width.Value;
            var heightScale = (double)ConversionProfiles.MaxHeight(profile) / height.Value;
            var scale = Math.Min(1.0, Math.Min(widthScale, heightScale));
            return (Even(width.Value * scale), Even(height.Value * scale));
        }

        /// <summary>
        /// ffmpeg's -readrate for a source: how many times real time it may be read and stay under
        /// <see cref="ReadLimitBytesPerSecond"/>. Never below real time; a source that dense is read as it plays.
        /// </summary>
        /// <param name="sourceBitrate">The whole file's bitrate in bits a second, or null when unknown.</param>
        /// <returns>The multiple, or null when the bitrate is unknown and nothing can be worked out from it.</returns>
        public static double? ReadRate(long? sourceBitrate)
        {
            if (sourceBitrate is not > 0)
            {
                return null;
            }

            return Math.Max(1, ReadLimitBytesPerSecond * 8.0 / sourceBitrate.Value);
        }

        /// <summary>
        /// The title an audio track carries in the copy. A title naming the source's layout ("Surround 7.1", "5.1",
        /// "6ch", "Atmos") would say the wrong thing once the copy has fewer channels, so those words are taken out and the
        /// copy's own layout is named instead. Every other word stays as it was: the title is how EchoFin tells a track
        /// is audio description.
        /// </summary>
        /// <param name="title">The source track's title, if it has one.</param>
        /// <param name="sourceChannels">How many channels the source track has, or null when unknown.</param>
        /// <param name="channels">How many channels the copy's track has.</param>
        /// <returns>The copy's title, or the source's own when the channels stay the same or are not known.</returns>
        public static string? AudioTitle(string? title, int? sourceChannels, int channels)
        {
            if (string.IsNullOrWhiteSpace(title) || sourceChannels is not { } source || source == channels)
            {
                return title;
            }

            var rest = LayoutWords().Replace(title, " ");
            rest = EmptyBrackets().Replace(rest, " ");
            rest = Spaces().Replace(rest, " ").Trim(' ', '-', ',', '|', '/', ':');
            var layout = LayoutName(channels);
            return rest.Length == 0 ? layout : rest + " (" + layout + ")";
        }

        /// <summary>
        /// Whether a picture is HDR and deep enough in colour to be tone-mapped (as the server's live streams decide).
        /// </summary>
        /// <param name="video">The picture.</param>
        /// <returns>True when it is tone-mapped to SDR.</returns>
        public static bool IsHdr(MediaStream video)
        {
            ArgumentNullException.ThrowIfNull(video);

            var depth = video.BitDepth ?? (video.PixelFormat?.Contains("10", StringComparison.Ordinal) == true ? 10 : 8);
            return video.VideoRange == VideoRange.HDR && depth >= 10;
        }

        private static IEnumerable<string> VideoOptions(string output, bool copy, ConversionProfile profile, MediaStream video, int? width, int? height, bool scaling, bool hdr, bool hardware, ConversionInput input)
        {
            if (copy)
            {
                return new[] { "-c:" + output, "copy" };
            }

            var rate = ConversionProfiles.VideoBitrate(profile);
            var frames = video.RealFrameRate ?? video.AverageFrameRate ?? 24;
            var keyframes = Math.Clamp((int)Math.Round(frames * 3), 24, 180).ToString(CultureInfo.InvariantCulture);
            var options = new List<string>
            {
                "-c:" + output,
                VideoEncoder,
                "-b:" + output,
                Number(rate),
                "-maxrate:" + output,
                Number(rate),
                "-bufsize:" + output,
                Number(rate * 2),
                "-profile:" + output,
                "high",
                "-level:" + output,
                "41",
                "-g:" + output,
                keyframes,
                "-keyint_min:" + output,
                keyframes,
                "-filter:" + output,
                VideoFilter(video, width, height, scaling, hdr, hardware, input),
            };
            return options;
        }

        private static string VideoFilter(MediaStream video, int? width, int? height, bool scaling, bool hdr, bool hardware, ConversionInput input)
        {
            var size = scaling ? string.Format(CultureInfo.InvariantCulture, "w={0}:h={1}:", width, height) : string.Empty;
            var tonemap = string.Format(
                CultureInfo.InvariantCulture,
                "tonemap_opencl=format=nv12:p=bt709:t=bt709:m=bt709:tonemap={0}:peak={1}:desat={2}",
                input.TonemapAlgorithm,
                input.TonemapPeak,
                input.TonemapDesat);
            var filters = new List<string> { ColourProperties(video, hdr) };
            if (hardware)
            {
                // Hardware frames throughout; HDR goes out to OpenCL for the tone-mapping and back.
                if (hdr)
                {
                    filters.Add("vpp_rkrga=" + size + "format=p010");
                    filters.Add("hwmap=derive_device=opencl");
                    filters.Add(tonemap);
                    filters.Add("hwmap=derive_device=rkmpp:reverse=1");
                    filters.Add("format=drm_prime");
                }
                else
                {
                    filters.Add("vpp_rkrga=" + size + "format=nv12:afbc=1");
                }

                return string.Join(',', filters);
            }

            // Decoded in software (a codec or depth the hardware does not take, or an interlaced picture): the encoder
            // takes frames from memory.
            if (video.IsInterlaced)
            {
                filters.Add("yadif=0:-1:0");
            }

            if (scaling)
            {
                filters.Add(string.Format(CultureInfo.InvariantCulture, "scale={0}:{1}", width, height));
            }

            if (hdr)
            {
                filters.Add("format=yuv420p10le");
                filters.Add("hwupload=derive_device=opencl");
                filters.Add(tonemap);
                filters.Add("hwdownload");
            }

            filters.Add("format=nv12");
            return string.Join(',', filters);
        }

        private static string ColourProperties(MediaStream video, bool hdr)
        {
            if (!hdr)
            {
                return "setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709";
            }

            return Is(video.ColorTransfer, "arib-std-b67")
                ? "setparams=color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc"
                : "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc";
        }

        private static (IEnumerable<string> Options, long Bitrate, int Channels) AudioOptions(string output, MediaStream audio, ConversionProfile profile, double downmixBoost)
        {
            var channels = ConversionProfiles.Channels(profile, audio.Channels);
            var rate = ConversionProfiles.AudioBitrate(profile, channels);

            // AAC that is already about this size, with no more channels than this profile keeps, is copied as it is.
            var plainAac = Is(audio.Codec, "aac") && (string.IsNullOrEmpty(audio.Profile) || Is(audio.Profile, "LC"));
            if (plainAac && audio.Channels is { } sourceChannels && sourceChannels <= channels && audio.BitRate is { } sourceRate && sourceRate <= rate * ConversionProfiles.CopyAllowance)
            {
                return (new[] { "-c:" + output, "copy" }, sourceRate, sourceChannels);
            }

            var options = new List<string>
            {
                "-c:" + output,
                AudioEncoder,
                "-b:" + output,
                Number(rate),
                "-ac:" + output,
                Number(channels),
            };
            if (audio.SampleRate is > 48000)
            {
                options.AddRange(new[] { "-ar:" + output, "48000" });
            }

            // Brought down to stereo, it gets the same boost the server's live streams give it.
            if (channels <= 2 && audio.Channels is > 2 && Math.Abs(downmixBoost - 1) > 0.001)
            {
                options.AddRange(new[] { "-filter:" + output, "volume=" + downmixBoost.ToString(CultureInfo.InvariantCulture) });
            }

            return (options, rate, channels);
        }

        private static string? SubtitleCodec(MediaStream subtitle)
        {
            var codec = (subtitle.Codec ?? string.Empty).ToLowerInvariant();
            if (Is(codec, "mov_text"))
            {
                // An MP4's text subtitles: still text, in the form Matroska carries.
                return "srt";
            }

            return _copiedSubtitles.Contains(codec) ? "copy" : null;
        }

        private static IEnumerable<string> Tags(string output, MediaStream stream, int? channels)
        {
            var tags = new List<string>();
            if (!string.IsNullOrWhiteSpace(stream.Language) && !Is(stream.Language, "und"))
            {
                tags.AddRange(new[] { "-metadata:s:" + output, "language=" + stream.Language });
            }

            // An audio track's title follows its channels; anything else keeps the source's as it is.
            var title = channels is { } kept ? AudioTitle(stream.Title, stream.Channels, kept) : stream.Title;
            if (!string.IsNullOrWhiteSpace(title))
            {
                tags.AddRange(new[] { "-metadata:s:" + output, "title=" + title });
            }

            return tags;
        }

        private static MediaStream? ChooseVideo(IReadOnlyList<MediaStream> streams)
        {
            var pictures = streams.Where(stream => stream.Type == MediaStreamType.Video).ToList();
            return pictures.FirstOrDefault(stream => stream.IsDefault) ?? pictures.FirstOrDefault();
        }

        private static bool CanCopyVideo(MediaStream video, ConversionProfile profile)
        {
            // Only a picture already inside the profile in every way: H.264, 8-bit, SDR, not interlaced, no bigger, and
            // known to be no more than a little over its bitrate.
            return Is(video.Codec, "h264")
                && _eightBitFormats.Contains((video.PixelFormat ?? string.Empty).ToLowerInvariant())
                && video.VideoRange != VideoRange.HDR
                && !video.IsInterlaced
                && video.Width is { } width && width <= ConversionProfiles.MaxWidth(profile)
                && video.Height is { } height && height <= ConversionProfiles.MaxHeight(profile)
                && video.BitRate is { } rate && rate <= ConversionProfiles.VideoBitrate(profile) * ConversionProfiles.CopyAllowance;
        }

        private static bool CanDecodeInHardware(MediaStream video, IReadOnlyCollection<string> hardwareCodecs)
        {
            // An interlaced picture is decoded in software so it can be deinterlaced: the hardware path has no deinterlacer.
            if (video.IsInterlaced)
            {
                return false;
            }

            var codec = (video.Codec ?? string.Empty).ToLowerInvariant() switch
            {
                "avc" => "h264",
                "h265" => "hevc",
                var other => other,
            };
            if (!hardwareCodecs.Any(allowed => Is(allowed, codec)))
            {
                return false;
            }

            var format = (video.PixelFormat ?? string.Empty).ToLowerInvariant();
            if (_eightBitFormats.Contains(format))
            {
                return _eightBitHardwareCodecs.Contains(codec);
            }

            return format == "yuv420p10le" && _tenBitHardwareCodecs.Contains(codec);
        }

        private static string LayoutName(int channels) => channels switch
        {
            1 => "Mono",
            2 => "Stereo",
            6 => "Surround 5.1",
            8 => "Surround 7.1",
            _ => channels.ToString(CultureInfo.InvariantCulture) + " channels",
        };

        private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2);

        private static bool Is(string? value, string expected) => string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        private static string Describe(MediaStream stream)
        {
            return string.Format(CultureInfo.InvariantCulture, "track {0} ({1} {2})", stream.Index, stream.Type, stream.Codec);
        }

        [GeneratedRegex(@"\b(?:\d\.\d(?:\.\d)?(?: ?ch(?:annels?)?)?|surround|stereo|mono|atmos|\d+ ?ch(?:annels?)?)\b", RegexOptions.IgnoreCase)]
        private static partial Regex LayoutWords();

        [GeneratedRegex(@"[(\[]\s*[)\]]")]
        private static partial Regex EmptyBrackets();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();
    }
}

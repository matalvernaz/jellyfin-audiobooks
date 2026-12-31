using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Conversions;
using Xunit;

namespace Jellyfin.Providers.Tests.Conversions
{
    /// <summary>
    /// The ffmpeg arguments for each profile, built from what probing found, with nothing run: the tracks kept and their
    /// tags, the picture's size and path through the hardware, HDR, and the subtitles. The sources are shaped like the
    /// library's own files (Captain Underpants S01E05: the audio description first, before the picture).
    /// </summary>
    public class ConversionArgumentsTests
    {
        private static readonly string[] _hardware = { "h264", "hevc", "av1", "vp9", "mpeg2video", "mpeg4" };

        private static MediaStream Picture(int index = 1, string codec = "h264", int width = 1920, int height = 1080, string format = "yuv420p", int? bitrate = null) => new()
        {
            Index = index,
            Type = MediaStreamType.Video,
            Codec = codec,
            Width = width,
            Height = height,
            PixelFormat = format,
            BitDepth = format.Contains("10", StringComparison.Ordinal) ? 10 : 8,
            BitRate = bitrate,
            IsDefault = true,
            RealFrameRate = 23.976f,
        };

        private static MediaStream Sound(int index, string codec, int channels, string? title, string language = "eng", int? bitrate = null, string? profile = null) => new()
        {
            Index = index,
            Type = MediaStreamType.Audio,
            Codec = codec,
            Channels = channels,
            Title = title,
            Language = language,
            BitRate = bitrate,
            Profile = profile,
            SampleRate = 48000,
        };

        private static MediaStream Words(int index, string codec, string language = "eng", string? title = null) => new()
        {
            Index = index,
            Type = MediaStreamType.Subtitle,
            Codec = codec,
            Language = language,
            Title = title,
        };

        /// <summary>The library's described episode: AD stereo first, the picture, 5.1, and two text subtitles.</summary>
        private static List<MediaStream> DescribedEpisode() => new()
        {
            Sound(0, "mp3", 2, "AD"),
            Picture(1),
            Sound(2, "eac3", 6, "original"),
            Words(3, "subrip", "eng", "English"),
            Words(4, "subrip", "nor", "Norwegian"),
        };

        private static ConversionPlan Build(IReadOnlyList<MediaStream> streams, ConversionProfile profile = ConversionProfile.Smaller, IReadOnlyList<MediaAttachment>? attachments = null, IReadOnlyCollection<string>? hardware = null, double boost = 2, long? sourceBitrate = null)
        {
            return ConversionArguments.Build(new ConversionInput
            {
                SourcePath = "/media/TV shows/Show/Season 1/Episode.mkv",
                OutputPath = "/media/.echofin-conversions/0123.mkv.part",
                Profile = profile,
                Streams = streams,
                Attachments = attachments ?? Array.Empty<MediaAttachment>(),
                HardwareDecodingCodecs = hardware ?? _hardware,
                DownmixBoost = boost,
                SourceBitrate = sourceBitrate,
            });
        }

        /// <summary>The value given for an option, or null when it is not there.</summary>
        private static string? Option(ConversionPlan plan, string name)
        {
            var at = plan.Arguments.ToList().IndexOf(name);
            return at < 0 || at + 1 >= plan.Arguments.Count ? null : plan.Arguments[at + 1];
        }

        /// <summary>Every value given for an option.</summary>
        private static List<string> Options(ConversionPlan plan, string name)
        {
            return plan.Arguments.Select((argument, at) => (argument, at)).Where(pair => pair.argument == name && pair.at + 1 < plan.Arguments.Count).Select(pair => plan.Arguments[pair.at + 1]).ToList();
        }

        [Fact]
        public void SmallerKeepsEveryTrackInTheSourcesOrder()
        {
            var plan = Build(DescribedEpisode());

            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, plan.Kept);
            Assert.Equal(new[] { "0:0", "0:1", "0:2", "0:3", "0:4" }, Options(plan, "-map"));
            Assert.Empty(plan.LeftOut);
        }

        /// <summary>
        /// Audio description must still read as audio description: its title (what EchoFin tests) and language are
        /// written on the converted track, the dispositions are left to come across, and Matroska is told not to invent
        /// default flags of its own.
        /// </summary>
        [Fact]
        public void EveryAudioTrackKeepsItsTitleAndLanguage()
        {
            var plan = Build(DescribedEpisode());

            var tags = Options(plan, "-metadata:s:0").Concat(Options(plan, "-metadata:s:2")).ToList();
            Assert.Contains("title=AD", Options(plan, "-metadata:s:0"));
            Assert.Contains("language=eng", Options(plan, "-metadata:s:0"));
            Assert.Contains("title=original", Options(plan, "-metadata:s:2"));
            Assert.Contains("title=Norwegian", Options(plan, "-metadata:s:4"));
            Assert.Contains("language=nor", Options(plan, "-metadata:s:4"));
            Assert.Equal("passthrough", Option(plan, "-default_mode"));
            Assert.Equal(4, tags.Count);
        }

        /// <summary>
        /// The dispositions (default, visually impaired, forced) come across from the source, which ffmpeg does only when
        /// none is named; but then it marks the first subtitle default when the source marks none (seen on S01E05, whose
        /// English subtitles came out default). Naming one disposition by hand, on the picture, and changing nothing
        /// there stops that, and leaves the audio description's flags to come across untouched.
        /// </summary>
        [Fact]
        public void OnlyThePictureNamesADispositionAndItChangesNothing()
        {
            var plan = Build(DescribedEpisode());

            var named = plan.Arguments.Where(argument => argument.StartsWith("-disposition", StringComparison.Ordinal)).ToList();
            Assert.Equal(new[] { "-disposition:1" }, named);
            Assert.Equal("-attached_pic", Option(plan, "-disposition:1"));
        }

        [Fact]
        public void ACopiedPictureNamesTheSameDisposition()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "h264", 1280, 720, bitrate: 2_000_000), Words(1, "subrip") });

            Assert.Equal("-attached_pic", Option(plan, "-disposition:0"));
        }

        [Fact]
        public void SmallerMakesStereoAacAndKeepsFivePointOne()
        {
            var plan = Build(DescribedEpisode());

            Assert.Equal("libfdk_aac", Option(plan, "-c:0"));
            Assert.Equal("2", Option(plan, "-ac:0"));
            Assert.Equal("128000", Option(plan, "-b:0"));
            Assert.Equal("libfdk_aac", Option(plan, "-c:2"));
            Assert.Equal("6", Option(plan, "-ac:2"));
            Assert.Equal("320000", Option(plan, "-b:2"));
            Assert.Null(Option(plan, "-filter:2"));
        }

        /// <summary>At Smallest 5.1 comes down to stereo, with the boost the server's own streams give a downmix.</summary>
        [Fact]
        public void SmallestBringsSurroundDownToStereoWithTheServersBoost()
        {
            var plan = Build(DescribedEpisode(), ConversionProfile.Smallest);

            Assert.Equal("2", Option(plan, "-ac:2"));
            Assert.Equal("96000", Option(plan, "-b:2"));
            Assert.Equal("volume=2", Option(plan, "-filter:2"));
            Assert.Equal("2", Option(plan, "-ac:0"));
            Assert.Null(Option(plan, "-filter:0"));
        }

        [Fact]
        public void SevenPointOneComesDownToFivePointOneAtSmaller()
        {
            var plan = Build(new List<MediaStream> { Picture(0), Sound(1, "truehd", 8, "Surround 7.1") });

            Assert.Equal("6", Option(plan, "-ac:1"));
        }

        /// <summary>
        /// A title naming the source's layout names the copy's instead once the channels come down: "Surround 7.1" on a
        /// track that is now 5.1 or stereo says the wrong thing. Everything else in the title stays, audio description's
        /// wording first among it.
        /// </summary>
        [Theory]
        [InlineData("Surround 7.1", "truehd", 8, ConversionProfile.Smaller, "Surround 5.1")]
        [InlineData("Surround 7.1", "truehd", 8, ConversionProfile.Smallest, "Stereo")]
        [InlineData("Surround", "aac", 6, ConversionProfile.Smallest, "Stereo")]
        [InlineData("English - TrueHD 7.1 Atmos", "truehd", 8, ConversionProfile.Smaller, "English - TrueHD (Surround 5.1)")]
        [InlineData("AD 5.1", "eac3", 6, ConversionProfile.Smallest, "AD (Stereo)")]
        [InlineData("Audio Description 5.1ch", "ac3", 6, ConversionProfile.Smallest, "Audio Description (Stereo)")]
        [InlineData("original", "eac3", 6, ConversionProfile.Smallest, "original (Stereo)")]
        [InlineData("Commentary [6 channels]", "dts", 6, ConversionProfile.Smallest, "Commentary (Stereo)")]
        public void ATitleNamingTheSourcesLayoutNamesTheCopysInstead(string title, string codec, int channels, ConversionProfile profile, string expected)
        {
            var plan = Build(new List<MediaStream> { Picture(0), Sound(1, codec, channels, title) }, profile);

            Assert.Contains("title=" + expected, Options(plan, "-metadata:s:1"));
            Assert.Single(Options(plan, "-metadata:s:1"), tag => tag.StartsWith("title=", StringComparison.Ordinal));
        }

        /// <summary>Where the channels stay as they were, the title is the source's, word for word.</summary>
        [Theory]
        [InlineData("AD", "mp3", 2, ConversionProfile.Smallest)]
        [InlineData("Surround 5.1", "eac3", 6, ConversionProfile.Smaller)]
        [InlineData("Stereo", "aac", 2, ConversionProfile.Smaller)]
        [InlineData("Mono", "mp2", 1, ConversionProfile.Smallest)]
        public void ATitleIsLeftAloneWhenTheChannelsStay(string title, string codec, int channels, ConversionProfile profile)
        {
            var plan = Build(new List<MediaStream> { Picture(0), Sound(1, codec, channels, title, bitrate: 96000, profile: "LC") }, profile);

            Assert.Contains("title=" + title, Options(plan, "-metadata:s:1"));
        }

        [Fact]
        public void ATitleIsLeftAloneWhenTheSourcesChannelsAreUnknownAndNoTitleStaysNone()
        {
            Assert.Equal("Surround 7.1", ConversionArguments.AudioTitle("Surround 7.1", null, 2));
            Assert.Null(ConversionArguments.AudioTitle(null, 6, 2));
            var plan = Build(new List<MediaStream> { Picture(0), Sound(1, "eac3", 6, null) }, ConversionProfile.Smallest);
            Assert.DoesNotContain(Options(plan, "-metadata:s:1"), tag => tag.StartsWith("title=", StringComparison.Ordinal));
        }

        /// <summary>
        /// The source is read no faster than the limit: ffmpeg's -readrate, before the input, as a multiple of real time
        /// worked out from the file's bitrate. A 4K remux at 60 Mbit/s may be read at 3.333 times real time (25 MB/s).
        /// </summary>
        [Fact]
        public void TheSourceIsReadNoFasterThanTheLimit()
        {
            var plan = Build(DescribedEpisode(), sourceBitrate: 60_000_000);

            Assert.Equal("3.333", Option(plan, "-readrate"));
            Assert.True(plan.Arguments.ToList().IndexOf("-readrate") < plan.Arguments.ToList().IndexOf("-i"), "-readrate has to come before the input it limits");

            // This ffmpeg collapses to about real time above a rate of 4 with its own catch-up (measured live): the
            // catch-up is given, before the input too.
            Assert.Equal("1000", Option(plan, "-readrate_catchup"));
            Assert.True(plan.Arguments.ToList().IndexOf("-readrate_catchup") < plan.Arguments.ToList().IndexOf("-i"), "-readrate_catchup has to come before the input");
        }

        [Theory]
        [InlineData(5_000_000L, "40")]
        [InlineData(400_000_000L, "1")]
        public void TheReadRateFollowsTheBitrateButNeverDropsBelowRealTime(long bitrate, string expected)
        {
            Assert.Equal(expected, Option(Build(DescribedEpisode(), sourceBitrate: bitrate), "-readrate"));
        }

        [Fact]
        public void ASourceOfUnknownBitrateIsReadWithoutALimit()
        {
            Assert.Null(Option(Build(DescribedEpisode()), "-readrate"));
            Assert.Null(Option(Build(DescribedEpisode(), sourceBitrate: 0), "-readrate"));
            Assert.Null(Option(Build(DescribedEpisode()), "-readrate_catchup"));
        }

        [Fact]
        public void MonoStaysMono()
        {
            var plan = Build(new List<MediaStream> { Picture(0), Sound(1, "mp2", 1, "Mono") }, ConversionProfile.Smallest);

            Assert.Equal("1", Option(plan, "-ac:1"));
            Assert.Equal("48000", Option(plan, "-b:1"));
        }

        [Fact]
        public void AacAlreadyWithinTheProfileIsCopiedAndHeAacIsNot()
        {
            var plan = Build(new List<MediaStream>
            {
                Picture(0),
                Sound(1, "aac", 2, "Stereo", bitrate: 128_000, profile: "LC"),
                Sound(2, "aac", 2, "Commentary", bitrate: 128_000, profile: "HE-AAC"),
                Sound(3, "aac", 2, "Loud", bitrate: 256_000, profile: "LC"),
            });

            Assert.Equal("copy", Option(plan, "-c:1"));
            Assert.Equal("libfdk_aac", Option(plan, "-c:2"));
            Assert.Equal("libfdk_aac", Option(plan, "-c:3"));
        }

        [Fact]
        public void AHighSampleRateComesDownTo48000()
        {
            var high = Sound(1, "flac", 2, "Hi-Res");
            high.SampleRate = 96000;

            var plan = Build(new List<MediaStream> { Picture(0), high });

            Assert.Equal("48000", Option(plan, "-ar:1"));
        }

        /// <summary>
        /// The picture goes through the hardware exactly as the server's live streams go (the live log's filters): the
        /// Rockchip decoder, RGA scaling to the profile's box, h264_rkmpp at the profile's bitrate.
        /// </summary>
        [Fact]
        public void SmallerMakesThePicture720pWithTheHardwareEncoder()
        {
            var plan = Build(DescribedEpisode());

            Assert.Equal("h264_rkmpp", Option(plan, "-c:1"));
            Assert.Equal("2500000", Option(plan, "-b:1"));
            Assert.Equal("2500000", Option(plan, "-maxrate:1"));
            Assert.Equal("5000000", Option(plan, "-bufsize:1"));
            Assert.Equal("setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709,vpp_rkrga=w=1280:h=720:format=nv12:afbc=1", Option(plan, "-filter:1"));
            Assert.Equal("rkmpp", Option(plan, "-hwaccel"));
            Assert.Equal("drm_prime", Option(plan, "-hwaccel_output_format"));
            Assert.Equal("rga", Option(plan, "-afbc"));
            Assert.Equal("72", Option(plan, "-g:1"));
            Assert.True(plan.HardwareDecoded);
            Assert.False(plan.Tonemapped);
            Assert.DoesNotContain("hevc_rkmpp", plan.Arguments);
        }

        [Fact]
        public void SmallestMakesThePicture480pAtOneMegabit()
        {
            var plan = Build(DescribedEpisode(), ConversionProfile.Smallest);

            Assert.Equal("1000000", Option(plan, "-b:1"));
            Assert.Equal("2000000", Option(plan, "-bufsize:1"));
            Assert.Contains("vpp_rkrga=w=854:h=480:", Option(plan, "-filter:1"), StringComparison.Ordinal);
            Assert.Equal((854, 480), (plan.Width, plan.Height));
        }

        [Theory]
        [InlineData(1920, 1080, ConversionProfile.Smaller, 1280, 720)]
        [InlineData(1920, 1080, ConversionProfile.Smallest, 854, 480)]
        [InlineData(3840, 1606, ConversionProfile.Smaller, 1280, 536)]
        [InlineData(1440, 1080, ConversionProfile.Smaller, 960, 720)]
        [InlineData(1920, 800, ConversionProfile.Smallest, 854, 356)]
        [InlineData(640, 360, ConversionProfile.Smaller, 640, 360)]
        [InlineData(720, 480, ConversionProfile.Smallest, 720, 480)]
        public void ThePictureFitsTheBoxKeepingItsShapeInEvenNumbersAndNeverGrows(int width, int height, ConversionProfile profile, int expectedWidth, int expectedHeight)
        {
            Assert.Equal((expectedWidth, expectedHeight), ConversionArguments.Fit(width, height, profile));
        }

        [Fact]
        public void APictureAlreadySmallerThanTheBoxIsNotScaled()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "hevc", 640, 360), Sound(1, "ac3", 2, null) });

            Assert.Equal("setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709,vpp_rkrga=format=nv12:afbc=1", Option(plan, "-filter:0"));
        }

        /// <summary>HDR10 goes out to OpenCL for the tone-mapping and back, with the server's own tone-mapping settings.</summary>
        [Fact]
        public void HdrIsToneMappedToSdrThroughOpenCl()
        {
            var hdr = Picture(0, "hevc", 3840, 2160, "yuv420p10le");
            hdr.ColorTransfer = "smpte2084";
            hdr.ColorPrimaries = "bt2020";
            hdr.ColorSpace = "bt2020nc";

            var plan = Build(new List<MediaStream> { hdr, Sound(1, "truehd", 8, "Surround 7.1") });

            Assert.True(plan.Tonemapped);
            Assert.Equal(
                "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,vpp_rkrga=w=1280:h=720:format=p010,hwmap=derive_device=opencl,tonemap_opencl=format=nv12:p=bt709:t=bt709:m=bt709:tonemap=bt2390:peak=100:desat=0,hwmap=derive_device=rkmpp:reverse=1,format=drm_prime",
                Option(plan, "-filter:0"));
        }

        [Fact]
        public void HlgKeepsItsOwnTransferForTheToneMapping()
        {
            var hlg = Picture(0, "hevc", 3840, 2160, "yuv420p10le");
            hlg.ColorTransfer = "arib-std-b67";
            hlg.ColorPrimaries = "bt2020";

            var plan = Build(new List<MediaStream> { hlg });

            Assert.StartsWith("setparams=color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc,", Option(plan, "-filter:0"), StringComparison.Ordinal);
            Assert.True(plan.Tonemapped);
        }

        /// <summary>A codec the hardware does not take (VC-1 here) is decoded in software and handed to the encoder from memory.</summary>
        [Fact]
        public void ACodecTheHardwareDoesNotDecodeIsDecodedInSoftware()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "vc1"), Sound(1, "ac3", 6, null) });

            Assert.False(plan.HardwareDecoded);
            Assert.Null(Option(plan, "-hwaccel"));
            Assert.Equal("rkmpp=rk", Option(plan, "-init_hw_device"));
            Assert.Equal("setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709,scale=1280:720,format=nv12", Option(plan, "-filter:0"));
        }

        [Fact]
        public void TenBitH264IsDecodedInSoftware()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "h264", 1920, 1080, "yuv420p10le") });

            Assert.False(plan.HardwareDecoded);
        }

        [Fact]
        public void ACodecTheServerDoesNotDecodeInHardwareIsDecodedInSoftware()
        {
            var plan = Build(DescribedEpisode(), hardware: new[] { "hevc" });

            Assert.False(plan.HardwareDecoded);
            Assert.Null(Option(plan, "-hwaccel"));
        }

        [Fact]
        public void AnInterlacedPictureIsDeinterlacedInSoftware()
        {
            var interlaced = Picture(0, "mpeg2video", 720, 480);
            interlaced.IsInterlaced = true;

            var plan = Build(new List<MediaStream> { interlaced, Sound(1, "ac3", 2, null) }, ConversionProfile.Smallest);

            Assert.False(plan.HardwareDecoded);
            Assert.Equal("setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709,yadif=0:-1:0,format=nv12", Option(plan, "-filter:0"));
        }

        [Fact]
        public void HdrDecodedInSoftwareIsUploadedForTheToneMapping()
        {
            var hdr = Picture(0, "hevc", 1920, 1080, "yuv420p10le");
            hdr.ColorTransfer = "smpte2084";
            hdr.ColorPrimaries = "bt2020";

            var plan = Build(new List<MediaStream> { hdr }, hardware: Array.Empty<string>());

            Assert.Equal(new[] { "rkmpp=rk", "opencl=ocl@rk" }, Options(plan, "-init_hw_device"));
            Assert.Equal("ocl", Option(plan, "-filter_hw_device"));
            Assert.Equal(
                "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,scale=1280:720,format=yuv420p10le,hwupload=derive_device=opencl,tonemap_opencl=format=nv12:p=bt709:t=bt709:m=bt709:tonemap=bt2390:peak=100:desat=0,hwdownload,format=nv12",
                Option(plan, "-filter:0"));
        }

        /// <summary>H.264 already inside the profile is copied as it is: converting it would only lose quality.</summary>
        [Fact]
        public void APictureAlreadyInsideTheProfileIsCopied()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "h264", 1280, 720, bitrate: 2_000_000), Sound(1, "ac3", 2, null) });

            Assert.True(plan.VideoCopied);
            Assert.Equal("copy", Option(plan, "-c:0"));
            Assert.Null(Option(plan, "-hwaccel"));
            Assert.Null(Option(plan, "-init_hw_device"));
            Assert.Null(Option(plan, "-filter:0"));
        }

        [Fact]
        public void APictureOverTheProfilesBitrateIsConvertedEvenAtItsSize()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "h264", 1280, 720, bitrate: 4_000_000) });

            Assert.False(plan.VideoCopied);
            Assert.Equal("h264_rkmpp", Option(plan, "-c:0"));
        }

        [Fact]
        public void APictureOfUnknownBitrateIsConverted()
        {
            var plan = Build(new List<MediaStream> { Picture(0, "h264", 1280, 720) });

            Assert.False(plan.VideoCopied);
        }

        /// <summary>Text subtitles stay text (an MP4's become SubRip, which Matroska carries), pictures stay pictures, none burned in.</summary>
        [Fact]
        public void SubtitlesAreCopiedAsTheyAreNeverBurnedIn()
        {
            var plan = Build(new List<MediaStream>
            {
                Picture(0),
                Words(1, "PGSSUB", "eng", "English"),
                Words(2, "DVDSUB", "fre"),
                Words(3, "ass", "eng", "Signs"),
                Words(4, "mov_text", "spa"),
                Words(5, "webvtt", "ger"),
            });

            Assert.Equal("copy", Option(plan, "-c:1"));
            Assert.Equal("copy", Option(plan, "-c:2"));
            Assert.Equal("copy", Option(plan, "-c:3"));
            Assert.Equal("srt", Option(plan, "-c:4"));
            Assert.Equal("copy", Option(plan, "-c:5"));
            Assert.DoesNotContain(plan.Arguments, argument => argument.Contains("overlay", StringComparison.Ordinal) || argument.Contains("subtitles=", StringComparison.Ordinal));
            Assert.Null(Option(plan, "-filter_complex"));
        }

        [Fact]
        public void TeletextIsLeftOutAndTheLogSaysWhy()
        {
            var plan = Build(new List<MediaStream> { Picture(0), Words(1, "DVBTXT"), Sound(2, "mp2", 2, null) });

            Assert.Equal(new[] { 0, 2 }, plan.Kept);
            Assert.Equal("0:2", Options(plan, "-map")[1]);
            Assert.Equal("libfdk_aac", Option(plan, "-c:1"));
            Assert.Single(plan.LeftOut);
            Assert.Contains("track 1", plan.LeftOut[0], StringComparison.Ordinal);
        }

        /// <summary>Fonts for styled subtitles come across with their own tags, which are their file names and types.</summary>
        [Fact]
        public void AttachmentsComeAcrossWithTheirTags()
        {
            var plan = Build(
                new List<MediaStream> { Picture(0), Words(1, "ass") },
                attachments: new[] { new MediaAttachment { Index = 2, Codec = "ttf", FileName = "font.ttf", MimeType = "font/ttf" } });

            Assert.Equal(new[] { 0, 1, 2 }, plan.Kept);
            Assert.Equal("copy", Option(plan, "-c:2"));
            Assert.Equal("0:s:2", Option(plan, "-map_metadata:s:2"));
        }

        /// <summary>
        /// The mkvmerge statistics tags describe the source's tracks, so their automatic copy is turned off (an empty
        /// mapping); the file's own tags and chapters come across.
        /// </summary>
        [Fact]
        public void TheSourcesTrackStatisticsAreNotCopiedButTheFilesTagsAndChaptersAre()
        {
            var plan = Build(DescribedEpisode());

            Assert.Equal("-1", Option(plan, "-map_metadata:s:0"));
            Assert.Equal("0", Option(plan, "-map_metadata"));
            Assert.Equal("0", Option(plan, "-map_chapters"));
        }

        /// <summary>A real file, in Matroska, written last: the muxer goes back and writes the cues, so it seeks.</summary>
        [Fact]
        public void TheCopyIsWrittenAsAMatroskaFile()
        {
            var plan = Build(DescribedEpisode());

            Assert.Equal("matroska", Option(plan, "-f"));
            Assert.Equal("file:/media/.echofin-conversions/0123.mkv.part", plan.Arguments[^1]);
            Assert.Equal("file:/media/TV shows/Show/Season 1/Episode.mkv", Option(plan, "-i"));
            Assert.Equal("pipe:1", Option(plan, "-progress"));
        }

        [Fact]
        public void AFileWithNoPictureIsRefused()
        {
            Assert.Throws<ArgumentException>(() => Build(new List<MediaStream> { Sound(0, "aac", 2, null) }));
        }

        [Fact]
        public void TheBitrateIsTheSumOfWhatIsKept()
        {
            var plan = Build(DescribedEpisode());

            Assert.Equal(2_500_000 + 128_000 + 320_000, plan.Bitrate);
        }

        [Fact]
        public void TheProfilesSayWhatTheyCost()
        {
            var smaller = ConversionProfiles.Info(ConversionProfile.Smaller);
            var smallest = ConversionProfiles.Info(ConversionProfile.Smallest);

            Assert.Equal((1280, 720, 2_500_000, 128_000), (smaller.MaxWidth, smaller.MaxHeight, smaller.VideoBitrate, smaller.StereoAudioBitrate));
            Assert.Equal((854, 480, 1_000_000, 96_000), (smallest.MaxWidth, smallest.MaxHeight, smallest.VideoBitrate, smallest.StereoAudioBitrate));

            // About 1.2 gigabytes an hour, and about half a gigabyte (the sync plan's wording).
            Assert.InRange(smaller.BytesPerHour, 1_150_000_000, 1_250_000_000);
            Assert.InRange(smallest.BytesPerHour, 450_000_000, 550_000_000);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Providers.Tests.Podcasts;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.Conversions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Conversions
{
    /// <summary>
    /// The conversion service end to end with ffmpeg faked: one copy per item, version, profile and file, shared; the
    /// file replaced means a new copy; the unfinished file never served; failures with their reasons; the cap; the
    /// keeping times; letting go; somebody else's id; the phone that asked woken; a restart.
    /// </summary>
    public sealed class ConversionServiceTests : IDisposable
    {
        private const string SourceId = "5f2c7a1e9b3d4c6e8a0b1c2d3e4f5a6b";
        private const string AliceToken = "abababababababababababababababababababababababababababababababab";

        private static readonly DateTime _now = new(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc);
        private static readonly long _runTime = TimeSpan.FromMinutes(24).Ticks;

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "conversions-" + Guid.NewGuid().ToString("N"));
        private readonly ManualClock _clock = new(_now);
        private readonly FakeConversionEncoder _encoder = new();
        private readonly Mock<IPodcastPush> _push = new();
        private readonly Mock<ILibraryManager> _library = new();
        private readonly List<string> _libraryFolders = new();
        private readonly User _alice = new("alice", "auth-provider", "reset-provider");
        private readonly User _bob = new("bob", "auth-provider", "reset-provider");
        private readonly Episode _episode = new() { Id = Guid.NewGuid(), Name = "Captain Underpants and the Perilous Plot", RunTimeTicks = _runTime };
        private readonly List<ConversionService> _services = new();
        private ConversionConfiguration _configuration;
        private long _madeRunTime = _runTime;
        private bool _probeThrows;
        private int? _probeBitrate;
        private long? _probeSize;
        private bool _probeFindsNoPicture;
        private long? _probeRunTime;
        private long? _libraryRunTime = _runTime;

        public ConversionServiceTests()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "library"));
            Directory.CreateDirectory(Path.Combine(_folder, "data"));
            File.WriteAllBytes(SourcePath, new byte[5000]);
            File.SetLastWriteTimeUtc(SourcePath, _now.AddDays(-30));
            _configuration = new ConversionConfiguration { Folder = CopiesFolder };
            _libraryFolders.Add(Path.Combine(_folder, "library"));
            _library.Setup(x => x.GetVirtualFolders()).Returns(() => new List<VirtualFolderInfo> { new() { Name = "TV Shows", Locations = _libraryFolders.ToArray() } });
            _push.Setup(x => x.SendConversionNoticeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<ConversionNotice>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }

        private string SourcePath => Path.Combine(_folder, "library", "The.Epic.Tales.Of.Captain.Underpants.S01E05.mkv");

        private string CopiesFolder => Path.Combine(_folder, ".echofin-conversions");

        private string StatePath => Path.Combine(_folder, "data", ConversionStateFile.FileName);

        public void Dispose()
        {
            foreach (var service in _services)
            {
                service.Dispose();
            }

            Directory.Delete(_folder, true);
        }

        /// <summary>The episode's tracks as probing the source gives them: the audio description first.</summary>
        private static List<MediaStream> SourceStreams() => new()
        {
            new() { Index = 0, Type = MediaStreamType.Audio, Codec = "mp3", Channels = 2, Title = "AD", Language = "eng", IsDefault = true },
            new() { Index = 1, Type = MediaStreamType.Video, Codec = "h264", Width = 1920, Height = 1080, PixelFormat = "yuv420p", IsDefault = true },
            new() { Index = 2, Type = MediaStreamType.Audio, Codec = "eac3", Channels = 6, Title = "original", Language = "eng" },
            new() { Index = 3, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng", Title = "English" },
        };

        /// <summary>The copy's tracks as probing the made file gives them.</summary>
        private static List<MediaStream> MadeStreams() => new()
        {
            new() { Index = 0, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Title = "AD", Language = "eng", IsDefault = true },
            new() { Index = 1, Type = MediaStreamType.Video, Codec = "h264", Width = 1280, Height = 720, PixelFormat = "yuv420p", IsDefault = true },
            new() { Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Channels = 6, Title = "original", Language = "eng" },
            new() { Index = 3, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng", Title = "English" },
        };

        private ConversionService Service()
        {
            var sources = new Mock<IMediaSourceManager>();
            sources.Setup(x => x.GetStaticMediaSources(_episode, false, It.IsAny<User>()))
                .Returns(() => new List<MediaSourceInfo> { new() { Id = SourceId, Path = SourcePath, Protocol = MediaProtocol.File, RunTimeTicks = _libraryRunTime, MediaStreams = SourceStreams() } });
            var users = new Mock<IUserManager>();
            users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => new[] { _alice, _bob }.FirstOrDefault(user => user.Id.Equals(id)));
            var encoder = new Mock<IMediaEncoder>();
            encoder.Setup(x => x.SupportsEncoder("h264_rkmpp")).Returns(true);
            encoder.Setup(x => x.EncoderPath).Returns("/usr/lib/jellyfin-ffmpeg/ffmpeg");
            encoder.Setup(x => x.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((MediaInfoRequest request, CancellationToken _) => request.MediaSource.Path.EndsWith(".part", StringComparison.Ordinal)
                    ? new MediaBrowser.Model.MediaInfo.MediaInfo { RunTimeTicks = _madeRunTime, MediaStreams = MadeStreams() }
                    : _probeThrows ? throw new IOException("ffprobe could not read the file") : new MediaBrowser.Model.MediaInfo.MediaInfo
                    {
                        RunTimeTicks = _probeRunTime ?? _runTime,
                        Bitrate = _probeBitrate,
                        Size = _probeSize,
                        MediaStreams = _probeFindsNoPicture ? SourceStreams().Where(stream => stream.Type != MediaStreamType.Video).ToList() : SourceStreams(),
                    });
            var configuration = new Mock<IServerConfigurationManager>();
            configuration.Setup(x => x.GetConfiguration(ConversionConfigurationStore.StoreKey)).Returns(() => _configuration);
            configuration.Setup(x => x.GetConfiguration("encoding")).Returns(new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.rkmpp, HardwareDecodingCodecs = new[] { "h264", "hevc" }, DownMixAudioBoost = 2 });
            var service = new ConversionService(_library.Object, sources.Object, users.Object, encoder.Object, configuration.Object, _push.Object, NullLogger<ConversionService>.Instance, _encoder, _clock, StatePath);
            _services.Add(service);
            return service;
        }

        private Task<ConversionInfo> AskFor(ConversionService service, User user, ConversionProfile profile = ConversionProfile.Smaller, string? token = null)
            => service.RequestAsync(user, _episode, SourceId, profile, token, TestContext.Current.CancellationToken);

        private string[] FilesInCopies() => Directory.Exists(CopiesFolder) ? Directory.GetFiles(CopiesFolder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray() : Array.Empty<string>();

        [Fact]
        public async Task TheSameFileAtTheSameSizeIsOneCopyTwoPeopleShare()
        {
            var service = Service();

            var alices = await AskFor(service, _alice);
            var bobs = await AskFor(service, _bob);

            Assert.Equal(alices.Id, bobs.Id);
            Assert.Equal(ConversionState.Queued, bobs.State);
            Assert.NotNull(service.Get(_bob.Id, alices.Id));
            Assert.NotEqual(_episode.Id, alices.Id);
            Assert.False(alices.Id.Equals(Guid.Empty));
        }

        [Fact]
        public async Task AnotherProfileIsAnotherCopy()
        {
            var service = Service();

            var smaller = await AskFor(service, _alice, ConversionProfile.Smaller);
            var smallest = await AskFor(service, _alice, ConversionProfile.Smallest);

            Assert.NotEqual(smaller.Id, smallest.Id);
            Assert.True(smallest.EstimatedBytes < smaller.EstimatedBytes);
        }

        /// <summary>A describing service rewrote the file (new size, new time): the next request makes it again; the old copy stays its holder's.</summary>
        [Fact]
        public async Task AReplacedFileIsMadeAgain()
        {
            var service = Service();
            var before = await AskFor(service, _alice);

            await File.WriteAllBytesAsync(SourcePath, new byte[6000], TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(SourcePath, _now);
            var after = await AskFor(service, _bob);

            Assert.NotEqual(before.Id, after.Id);
            Assert.NotNull(service.Get(_alice.Id, before.Id));
            Assert.Null(service.Get(_bob.Id, before.Id));
        }

        [Fact]
        public async Task OnlyTheModifiedTimeChangingIsEnoughToMakeItAgain()
        {
            var service = Service();
            var before = await AskFor(service, _alice);

            File.SetLastWriteTimeUtc(SourcePath, _now.AddMinutes(-1));
            var after = await AskFor(service, _alice);

            Assert.NotEqual(before.Id, after.Id);
        }

        [Fact]
        public async Task ACopyIsMadeAndIsThenReadyWithWhatIsInIt()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);

            Assert.True(await service.MakeNextAsync(TestContext.Current.CancellationToken));

            var made = service.Get(_alice.Id, asked.Id)!;
            Assert.Equal(ConversionState.Ready, made.State);
            Assert.Equal(100, made.Progress);
            Assert.Equal(1000, made.Bytes);
            Assert.Matches("^\"[0-9a-f]{32}\"$", made.ETag);
            Assert.Equal(new[] { "AD", null, "original", "English" }.Select(title => title ?? string.Empty), made.Streams!.Select(stream => stream.Title ?? string.Empty));
            Assert.Equal("aac", made.Streams![0].Codec);
            Assert.Equal(new[] { asked.Id.ToString("N") + ".mkv" }, FilesInCopies());
            Assert.EndsWith(asked.Id.ToString("N") + ".mkv.part", _encoder.Runs.Single()[^1], StringComparison.Ordinal);
            Assert.Null(made.Reason);
        }

        /// <summary>While a copy is being made its file is the .part, which nothing serves: GetFile has nothing until it is renamed.</summary>
        [Fact]
        public async Task TheUnfinishedFileIsNeverServed()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var making = service.MakeNextAsync(TestContext.Current.CancellationToken);
            await _encoder.HalfWay.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            var halfWay = service.Get(_alice.Id, asked.Id)!;
            Assert.Equal(ConversionState.Converting, halfWay.State);
            Assert.Equal(50, halfWay.Progress);
            Assert.Null(halfWay.Bytes);
            Assert.Null(halfWay.ETag);
            Assert.Null(service.GetFile(_alice.Id, asked.Id));
            Assert.Equal(new[] { asked.Id.ToString("N") + ".mkv.part" }, FilesInCopies());

            _encoder.Hold.SetResult();
            await making;

            var file = service.GetFile(_alice.Id, asked.Id)!;
            Assert.EndsWith(".mkv", file.Path, StringComparison.Ordinal);
            Assert.Equal(new FileInfo(file.Path).Length, file.Length);
            Assert.Equal("Captain Underpants and the Perilous Plot (Smaller).mkv", file.FileName);
        }

        [Fact]
        public async Task AFailedRunSaysWhyAndLeavesNoFile()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            _encoder.ExitCode = 1;

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            var failed = service.Get(_alice.Id, asked.Id)!;
            Assert.Equal(ConversionState.Failed, failed.State);
            Assert.Equal(ConversionService.CouldNotMake, failed.Reason);
            Assert.Empty(FilesInCopies());
            Assert.Null(service.GetFile(_alice.Id, asked.Id));
        }

        /// <summary>Anything else going wrong (here the source cannot be probed) fails the copy and says so: it is never left "being made" for ever.</summary>
        [Fact]
        public async Task AProblemWhileMakingItFailsItRatherThanLeavingItBeingMade()
        {
            var service = Service();
            var asked = await AskFor(service, _alice, token: AliceToken);
            _probeThrows = true;

            Assert.True(await service.MakeNextAsync(TestContext.Current.CancellationToken));

            Assert.Equal(ConversionState.Failed, service.Get(_alice.Id, asked.Id)!.State);
            Assert.Equal(ConversionService.CouldNotMake, service.Get(_alice.Id, asked.Id)!.Reason);
            Assert.False(await service.MakeNextAsync(TestContext.Current.CancellationToken));
            _push.Verify(x => x.SendConversionNoticeAsync(_alice.Id, AliceToken, new ConversionNotice(asked.Id, _episode.Id, ConversionState.Failed), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ACopyThatCameOutShortIsNotKept()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            _madeRunTime = _runTime - TimeSpan.FromMinutes(3).Ticks;

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.Equal(ConversionService.CameOutShort, service.Get(_alice.Id, asked.Id)!.Reason);
            Assert.Empty(FilesInCopies());
        }

        [Fact]
        public async Task ACopyASecondShortIsKept()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            _madeRunTime = _runTime - TimeSpan.FromSeconds(1).Ticks;

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.Equal(ConversionState.Ready, service.Get(_alice.Id, asked.Id)!.State);
        }

        /// <summary>The copy reads its source no faster than the limit, worked out from the bitrate probing gave.</summary>
        [Fact]
        public async Task TheSourceIsReadNoFasterThanTheLimit()
        {
            _probeBitrate = 60_000_000;
            var service = Service();
            await AskFor(service, _alice);

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            var run = Assert.Single(_encoder.Runs).ToList();
            Assert.Equal("3.333", run[run.IndexOf("-readrate") + 1]);
        }

        /// <summary>With no bitrate from probing, the file's size and length give it: 1 GB over 24 minutes may be read 36 times faster than real time.</summary>
        [Fact]
        public async Task WithNoBitrateTheSizeAndLengthGiveTheReadRate()
        {
            _probeSize = 1_000_000_000;
            var service = Service();
            await AskFor(service, _alice);

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            var run = Assert.Single(_encoder.Runs).ToList();
            Assert.Equal("36", run[run.IndexOf("-readrate") + 1]);
        }

        /// <summary>
        /// A file found at making time to have no picture fails with the sentence alone; .NET's "(Parameter 'input')" was
        /// reaching the listener on the end of it.
        /// </summary>
        [Fact]
        public async Task AFileFoundToHaveNoPictureFailsWithThePlainSentence()
        {
            _probeFindsNoPicture = true;
            var service = Service();
            var asked = await AskFor(service, _alice);

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            var failed = service.Get(_alice.Id, asked.Id)!;
            Assert.Equal(ConversionState.Failed, failed.State);
            Assert.Equal("The file has no picture to make smaller.", failed.Reason);
            Assert.Empty(_encoder.Runs);
        }

        [Fact]
        public async Task ASourceThatWentAwayFailsWithThatReason()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            File.Delete(SourcePath);

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.Equal(ConversionService.SourceGone, service.Get(_alice.Id, asked.Id)!.Reason);
            Assert.Empty(_encoder.Runs);
        }

        /// <summary>Over the cap with nothing that may be taken: Failed with the sentence, and a later request, once there is room, is a new try.</summary>
        [Fact]
        public async Task WithNoRoomTheAnswerIsFailedWithTheSentence()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _encoder.Bytes = 900_000_000;
            var service = Service();
            await AskFor(service, _alice, ConversionProfile.Smaller);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            // 900 MB that alice has not fetched yet, and about 230 MB more asked for: over the gigabyte, and nothing may go.
            var refused = await AskFor(service, _bob, ConversionProfile.Smallest);

            Assert.Equal(ConversionState.Failed, refused.State);
            Assert.Equal(ConversionService.NoRoom, refused.Reason);
            Assert.Equal(ConversionService.NoRoom, service.Get(_bob.Id, refused.Id)!.Reason);

            // Room again (a bigger cap): a new request is a new try, not the failure handed back.
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 50 };
            var again = await AskFor(service, _bob, ConversionProfile.Smallest);
            Assert.Equal(ConversionState.Queued, again.State);
            Assert.NotEqual(refused.Id, again.Id);
        }

        /// <summary>Room is made from a copy every holder has fetched: its file goes, and so does its record.</summary>
        [Fact]
        public async Task RoomIsMadeByTakingACopyEveryHolderHas()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _encoder.Bytes = 900_000_000;
            var service = Service();
            var old = await AskFor(service, _alice, ConversionProfile.Smaller);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            service.MarkFetched(_alice.Id, old.Id);

            var next = await AskFor(service, _alice, ConversionProfile.Smallest);

            Assert.Equal(ConversionState.Queued, next.State);
            Assert.Null(service.Get(_alice.Id, old.Id));
            Assert.DoesNotContain(old.Id.ToString("N") + ".mkv", FilesInCopies());
        }

        /// <summary>
        /// A copy every holder has but somebody is downloading again is not taken to make room while its file is being
        /// sent: the download would lose its file part way (and on NFS the space would not even come back until it
        /// closed). Once the answer is done with it, it may go.
        /// </summary>
        [Fact]
        public async Task ACopyBeingSentIsNotTakenToMakeRoom()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _encoder.Bytes = 900_000_000;
            var service = Service();
            var old = await AskFor(service, _alice, ConversionProfile.Smaller);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            service.MarkFetched(_alice.Id, old.Id);
            var sending = service.GetFile(_alice.Id, old.Id);
            var alsoSending = service.GetFile(_alice.Id, old.Id);
            Assert.NotNull(sending?.Lease);

            var refused = await AskFor(service, _bob, ConversionProfile.Smallest);

            Assert.Equal(ConversionService.NoRoom, refused.Reason);
            Assert.NotNull(service.Get(_alice.Id, old.Id));

            // One answer done (its hold ended twice, which counts once): the other is still sending it.
            sending!.Lease!.Dispose();
            sending.Lease.Dispose();
            Assert.Equal(ConversionService.NoRoom, (await AskFor(service, _bob, ConversionProfile.Smallest)).Reason);

            alsoSending!.Lease!.Dispose();
            var next = await AskFor(service, _bob, ConversionProfile.Smallest);
            Assert.Equal(ConversionState.Queued, next.State);
            Assert.Null(service.Get(_alice.Id, old.Id));
        }

        /// <summary>A copy past its keeping time while it is being sent stays until the sending ends, and goes at the next look after.</summary>
        [Fact]
        public async Task ACopyBeingSentIsNotLetGoWhenItsKeepingTimeIsOver()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            service.MarkFetched(_alice.Id, asked.Id);
            var sending = service.GetFile(_alice.Id, asked.Id)!;

            _clock.Advance(TimeSpan.FromHours(49));
            service.Housekeep(_configuration, _clock.GetUtcNow().UtcDateTime, true);
            Assert.NotNull(service.Get(_alice.Id, asked.Id));
            Assert.Single(FilesInCopies());

            sending.Lease!.Dispose();
            service.Housekeep(_configuration, _clock.GetUtcNow().UtcDateTime, true);
            Assert.Null(service.Get(_alice.Id, asked.Id));
            Assert.Empty(FilesInCopies());
        }

        /// <summary>
        /// With no length known, a copy is estimated at its source's size: the old 2 MB let a copy of any size in under
        /// the cap. A 3 GB source of unknown length does not fit under a 1 GB cap.
        /// </summary>
        [Fact]
        public async Task WithNoLengthKnownTheEstimateIsTheSourcesSize()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _libraryRunTime = null;
            using (var source = new FileStream(SourcePath, FileMode.Open, FileAccess.Write))
            {
                source.SetLength(3_000_000_000);
            }

            var service = Service();
            var refused = await AskFor(service, _alice);

            Assert.Equal(3_002_000_000, refused.EstimatedBytes);
            Assert.Equal(ConversionService.NoRoom, refused.Reason);
        }

        /// <summary>
        /// The file read just before making it runs twenty hours, not the library's 24 minutes: estimated again, the copy
        /// does not fit under the cap, so it is not started and says why.
        /// </summary>
        [Fact]
        public async Task ACopyFoundLongerWhenItsFileIsReadIsNotStartedIfItWillNotFit()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            var service = Service();
            var asked = await AskFor(service, _alice);
            Assert.Equal(ConversionState.Queued, asked.State);
            _probeRunTime = TimeSpan.FromHours(20).Ticks;

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            var failed = service.Get(_alice.Id, asked.Id)!;
            Assert.Equal(ConversionState.Failed, failed.State);
            Assert.Equal(ConversionService.NoRoom, failed.Reason);
            Assert.Empty(_encoder.Runs);

            // Asked for again: room is held for the twenty hours found, so it is refused at once.
            var again = await AskFor(service, _alice);
            Assert.Equal(ConversionService.NoRoom, again.Reason);
            Assert.True(again.EstimatedBytes > 10_000_000_000, "the request forgot how long the file was found to be");
            Assert.Empty(_encoder.Runs);
        }

        /// <summary>
        /// A copy that came out bigger than its estimate is checked against the cap at its real size: room is made from a
        /// copy everyone has, so the copies are back under the cap.
        /// </summary>
        [Fact]
        public async Task AFinishedCopyOverTheCapMakesRoomFromACopyEveryoneHas()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _encoder.Bytes = 400_000_000;
            var service = Service();
            var old = await AskFor(service, _alice, ConversionProfile.Smaller);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            service.MarkFetched(_alice.Id, old.Id);
            var next = await AskFor(service, _bob, ConversionProfile.Smallest);
            Assert.Equal(ConversionState.Queued, next.State);

            _encoder.Bytes = 700_000_000;
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.Equal(ConversionState.Ready, service.Get(_bob.Id, next.Id)!.State);
            Assert.Null(service.Get(_alice.Id, old.Id));
            Assert.Equal(new[] { next.Id.ToString("N") + ".mkv" }, FilesInCopies());
        }

        /// <summary>
        /// A finished copy over its estimate that does not fit, with nothing that may go (50 MB over a 1 GB cap): not
        /// kept. It fails with the no-room sentence before anybody could fetch it, its file goes, and the other stays.
        /// Asked for again, room is held for the size it really came out at, so it is refused at once rather than made
        /// again only to be thrown away.
        /// </summary>
        [Fact]
        public async Task AFinishedCopyThatDoesNotFitIsNotKeptAndIsRefusedAtOnceAfter()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _encoder.Bytes = 400_000_000;
            var service = Service();
            var old = await AskFor(service, _alice, ConversionProfile.Smaller);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            var next = await AskFor(service, _bob, ConversionProfile.Smallest);

            _encoder.Bytes = 650_000_000;
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            var failed = service.Get(_bob.Id, next.Id)!;
            Assert.Equal(ConversionState.Failed, failed.State);
            Assert.Equal(ConversionService.NoRoom, failed.Reason);
            Assert.Null(service.GetFile(_bob.Id, next.Id));
            Assert.Equal(ConversionState.Ready, service.Get(_alice.Id, old.Id)!.State);
            Assert.Equal(new[] { old.Id.ToString("N") + ".mkv" }, FilesInCopies());

            var again = await AskFor(service, _bob, ConversionProfile.Smallest);
            Assert.Equal(ConversionService.NoRoom, again.Reason);
            Assert.Equal(650_000_000, again.EstimatedBytes);
            Assert.Equal(2, _encoder.Runs.Count);
        }

        /// <summary>
        /// Not fitting even with what may go taken: nothing is taken for a copy that is not kept. The fetched copy that
        /// could have gone stays, as does the one somebody is waiting for.
        /// </summary>
        [Fact]
        public async Task AFinishedCopyThatDoesNotFitTakesNothing()
        {
            _configuration = new ConversionConfiguration { Folder = CopiesFolder, CapGigabytes = 1 };
            _encoder.Bytes = 400_000_000;
            var service = Service();
            var fetched = await AskFor(service, _alice, ConversionProfile.Smaller);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            service.MarkFetched(_alice.Id, fetched.Id);
            _encoder.Bytes = 300_000_000;
            var waiting = await AskFor(service, _bob, ConversionProfile.Smallest);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            // A third copy, of the file as it was replaced: about 229 MB estimated, 750 MB made. Even with the fetched
            // copy taken, 300 + 750 MB is over the gigabyte.
            await File.WriteAllBytesAsync(SourcePath, new byte[6000], TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(SourcePath, _now);
            var third = await AskFor(service, _bob, ConversionProfile.Smallest);
            Assert.Equal(ConversionState.Queued, third.State);
            _encoder.Bytes = 750_000_000;
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.Equal(ConversionService.NoRoom, service.Get(_bob.Id, third.Id)!.Reason);
            Assert.Equal(ConversionState.Ready, service.Get(_alice.Id, fetched.Id)!.State);
            Assert.Equal(ConversionState.Ready, service.Get(_bob.Id, waiting.Id)!.State);
        }

        [Fact]
        public async Task LettingGoKeepsTheCopyForTheOtherHolderAndTheLastLettingGoRemovesIt()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            await AskFor(service, _bob);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.True(service.Release(_alice.Id, asked.Id));
            Assert.Null(service.Get(_alice.Id, asked.Id));
            Assert.NotNull(service.GetFile(_bob.Id, asked.Id));
            Assert.Single(FilesInCopies());

            Assert.True(service.Release(_bob.Id, asked.Id));
            Assert.Null(service.Get(_bob.Id, asked.Id));
            Assert.Empty(FilesInCopies());
            Assert.False(service.Release(_bob.Id, asked.Id));
        }

        [Fact]
        public async Task LettingGoOfACopyBeingMadeStopsIt()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var making = service.MakeNextAsync(TestContext.Current.CancellationToken);
            await _encoder.HalfWay.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.True(service.Release(_alice.Id, asked.Id));
            Assert.True(await making.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

            Assert.Null(service.Get(_alice.Id, asked.Id));
            Assert.Empty(FilesInCopies());
        }

        /// <summary>A copy goes 48 hours after the phone fetched all of it, file and all.</summary>
        [Fact]
        public async Task AFetchedCopyGoesFortyEightHoursLater()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);
            service.MarkFetched(_alice.Id, asked.Id);

            _clock.Advance(TimeSpan.FromHours(47));
            service.Housekeep(_configuration, _clock.GetUtcNow().UtcDateTime, true);
            Assert.NotNull(service.Get(_alice.Id, asked.Id));

            _clock.Advance(TimeSpan.FromHours(2));
            service.Housekeep(_configuration, _clock.GetUtcNow().UtcDateTime, true);
            Assert.Null(service.Get(_alice.Id, asked.Id));
            Assert.Empty(FilesInCopies());
        }

        [Fact]
        public async Task ACopyNobodyFetchedGoesAfterSevenDays()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            _clock.Advance(TimeSpan.FromDays(6.9));
            service.Housekeep(_configuration, _clock.GetUtcNow().UtcDateTime, true);
            Assert.NotNull(service.Get(_alice.Id, asked.Id));

            _clock.Advance(TimeSpan.FromDays(0.2));
            service.Housekeep(_configuration, _clock.GetUtcNow().UtcDateTime, true);
            Assert.Null(service.Get(_alice.Id, asked.Id));
            Assert.Empty(FilesInCopies());
        }

        /// <summary>An id is only ever the asking user's: anybody else holding no copy with it gets nothing, and cannot let it go.</summary>
        [Fact]
        public async Task SomebodyElsesIdIsNotTheirs()
        {
            var service = Service();
            var asked = await AskFor(service, _alice);
            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            Assert.Null(service.Get(_bob.Id, asked.Id));
            Assert.Null(service.GetFile(_bob.Id, asked.Id));
            Assert.False(service.Release(_bob.Id, asked.Id));
            service.MarkFetched(_bob.Id, asked.Id);
            Assert.NotNull(service.GetFile(_alice.Id, asked.Id));
        }

        /// <summary>The phone that asked is woken by a silent notification naming the copy, ready or failed.</summary>
        [Fact]
        public async Task ThePhoneThatAskedIsWokenWhenItIsReady()
        {
            var service = Service();
            var asked = await AskFor(service, _alice, token: AliceToken.ToUpperInvariant());
            await AskFor(service, _bob);

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            _push.Verify(x => x.SendConversionNoticeAsync(_alice.Id, AliceToken, new ConversionNotice(asked.Id, _episode.Id, ConversionState.Ready), It.IsAny<CancellationToken>()), Times.Once);
            _push.Verify(x => x.SendConversionNoticeAsync(_bob.Id, It.IsAny<string>(), It.IsAny<ConversionNotice>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ThePhoneThatAskedIsWokenWhenItFailed()
        {
            var service = Service();
            var asked = await AskFor(service, _alice, token: AliceToken);
            _encoder.ExitCode = 1;

            await service.MakeNextAsync(TestContext.Current.CancellationToken);

            _push.Verify(x => x.SendConversionNoticeAsync(_alice.Id, AliceToken, new ConversionNotice(asked.Id, _episode.Id, ConversionState.Failed), It.IsAny<CancellationToken>()), Times.Once);
        }

        /// <summary>A restart keeps what was made, starts again what was being made, and clears the folder of files no copy names.</summary>
        [Fact]
        public async Task ARestartKeepsFinishedCopiesAndStartsTheRestAgain()
        {
            var first = Service();
            var made = await AskFor(first, _alice, ConversionProfile.Smaller);
            await first.MakeNextAsync(TestContext.Current.CancellationToken);
            var interrupted = await AskFor(first, _alice, ConversionProfile.Smallest);
            _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = new CancellationTokenSource();
            var making = first.MakeNextAsync(stop.Token);
            await _encoder.HalfWay.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var stray = Path.Combine(CopiesFolder, Guid.NewGuid().ToString("N") + ".mkv");
            await File.WriteAllBytesAsync(stray, new byte[3], TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(CopiesFolder, "notes.txt"), new byte[3], TestContext.Current.CancellationToken);

            var second = Service();
            Assert.Equal(ConversionState.Ready, second.Get(_alice.Id, made.Id)!.State);
            Assert.Equal(ConversionState.Queued, second.Get(_alice.Id, interrupted.Id)!.State);
            second.Sweep(CopiesFolder);
            Assert.Equal(new[] { made.Id.ToString("N") + ".mkv", "notes.txt" }, FilesInCopies());

            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => making);
        }

        [Fact]
        public async Task TheQueuePositionCountsTheCopyBeingMade()
        {
            var service = Service();
            var first = await AskFor(service, _alice, ConversionProfile.Smaller);
            var second = await AskFor(service, _alice, ConversionProfile.Smallest);
            Assert.Equal((0, 1), (first.QueuePosition, second.QueuePosition));

            _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var making = service.MakeNextAsync(TestContext.Current.CancellationToken);
            await _encoder.HalfWay.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.Null(service.Get(_alice.Id, first.Id)!.QueuePosition);
            Assert.Equal(1, service.Get(_alice.Id, second.Id)!.QueuePosition);
            _encoder.Hold.SetResult();
            await making;
        }

        /// <summary>The copies' folder inside a library would be scanned: the server then makes no copies and offers none.</summary>
        [Fact]
        public async Task AFolderInsideALibraryTurnsTheCopiesOff()
        {
            var service = Service();
            Assert.NotNull(service.Profiles());

            _libraryFolders.Add(_folder);
            var later = Service();

            Assert.Null(later.Profiles());
            await Assert.ThrowsAsync<InvalidOperationException>(() => AskFor(later, _alice));
        }

        /// <summary>
        /// The server's container disposes the service once for each way it is registered (itself, IConversions, the
        /// hosted service), so a second dispose must do nothing (the integration tests' hosts failed on it).
        /// </summary>
        [Fact]
        public async Task ItStartsStopsAndIsDisposedMoreThanOnce()
        {
            var service = Service();

            await service.StartAsync(TestContext.Current.CancellationToken);
            await service.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            service.Dispose();
            service.Dispose();
            await service.StopAsync(TestContext.Current.CancellationToken);
        }

        [Fact]
        public void NoFolderMeansNoCopies()
        {
            _configuration = new ConversionConfiguration();

            Assert.Null(Service().Profiles());
        }

        [Fact]
        public async Task AVersionThatIsNotTheItemsIsRefused()
        {
            var service = Service();

            await Assert.ThrowsAsync<ArgumentException>(() => service.RequestAsync(_alice, _episode, "00000000000000000000000000000000", ConversionProfile.Smaller, null, TestContext.Current.CancellationToken));
            Assert.Equal(ConversionState.Queued, (await AskFor(service, _alice)).State);
        }
    }
}

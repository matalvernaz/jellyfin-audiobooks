using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using Info = MediaBrowser.Model.MediaInfo.MediaInfo;

namespace Jellyfin.Providers.Tests.MediaInfo;

/// <summary>
/// What a stacked book's runtime and chapter timeline are allowed to become
/// when one of its parts cannot be read.
/// </summary>
/// <remarks>
/// The aggregate already declined to restate a total it could not compute, and
/// said so in a comment. It could not hold, because the caller had overwritten
/// the total with the FIRST part's length before calling it: a thirty-minute
/// book whose second part would not probe came back as a ten-minute one, and
/// the partial chapter list was saved over the good one, moving every later
/// chapter to a time the audio never reaches.
/// </remarks>
[Collection(AudioBookAggregateCollection.Name)]
public sealed class AudioBookAggregateRuntimeTests : IDisposable
{
    // These set three of BaseItem's statics and now put them back; see
    // AudioBookAggregateCollection for why they also run alone.
    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IServerConfigurationManager? _previousConfigurationManager = BaseItem.ConfigurationManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager = BaseItem.MediaSourceManager;

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.ConfigurationManager = _previousConfigurationManager;
        BaseItem.MediaSourceManager = _previousMediaSourceManager;
    }

    private static async Task<(long? RunTime, IReadOnlyList<ChapterInfo>? Saved)> ProbeThreePartBook(
        bool secondPartUnreadable, bool hasLockedChapters = false)
    {
        var library = new Mock<ILibraryManager>();
        var p2Id = Guid.NewGuid();
        var p3Id = Guid.NewGuid();
        library.Setup(x => x.GetNewItemId("/audit/part2.mp3", typeof(AudioBook))).Returns(p2Id);
        library.Setup(x => x.GetNewItemId("/audit/part3.mp3", typeof(AudioBook))).Returns(p3Id);
        BaseItem.LibraryManager = library.Object;
        var paths = new Mock<IServerApplicationPaths>();
        paths.SetupGet(x => x.InternalMetadataPath).Returns("/audit/metadata");
        var config = new Mock<IServerConfigurationManager>();
        config.SetupGet(x => x.ApplicationPaths).Returns(paths.Object);
        BaseItem.ConfigurationManager = config.Object;
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(x => x.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .Returns<MediaInfoRequest, CancellationToken>((r, _) => Task.FromResult(new Info
            {
                RunTimeTicks = secondPartUnreadable
                    && r.MediaSource.Path.EndsWith("part2.mp3", StringComparison.Ordinal)
                    ? null : TimeSpan.FromMinutes(10).Ticks,
                MediaStreams = new List<MediaStream>(),
                Chapters = Array.Empty<ChapterInfo>()
            }));
        IReadOnlyList<ChapterInfo>? saved = null;
        var chapters = new Mock<IChapterManager>();
        chapters.Setup(x => x.GetChapters(It.IsAny<Guid>())).Returns(
            hasLockedChapters
                ? new[] { new ChapterInfo { Name = "Hand edited chapter", StartPositionTicks = 0 } }
                : Array.Empty<ChapterInfo>());
        chapters.Setup(x => x.SaveChapters(It.IsAny<BaseItem>(), It.IsAny<IReadOnlyList<ChapterInfo>>()))
            .Callback<BaseItem, IReadOnlyList<ChapterInfo>>((_, value) => saved = value);
        var lyricResolver = new LyricResolver(
            Mock.Of<ILogger<LyricResolver>>(),
            Mock.Of<ILocalizationManager>(),
            encoder.Object,
            Mock.Of<IFileSystem>(),
            new NamingOptions());
        var prober = new AudioFileProber(
            Mock.Of<ILogger<AudioFileProber>>(),
            Mock.Of<IMediaSourceManager>(),
            encoder.Object,
            library.Object,
            lyricResolver,
            Mock.Of<ILyricManager>(),
            Mock.Of<IMediaStreamRepository>(),
            chapters.Object);
        var book = new AudioBook
        {
            Id = Guid.NewGuid(), Name = "Audit book", Path = "/audit/part1.mp3", IsLocked = true,
            AdditionalParts = new[] { "/audit/part2.mp3", "/audit/part3.mp3" },
            RunTimeTicks = TimeSpan.FromMinutes(30).Ticks
        };
        var dirs = new Mock<IDirectoryService>();
        dirs.Setup(x => x.GetFilePaths(It.IsAny<string>(), It.IsAny<bool>())).Returns(Array.Empty<string>());
        await prober.Probe(book, new MetadataRefreshOptions(dirs.Object), CancellationToken.None);
        return (book.RunTimeTicks, saved);
    }

    [Fact]
    public async Task EveryPartReadableRestatesTheWholeBook()
    {
        var (runTime, saved) = await ProbeThreePartBook(secondPartUnreadable: false);

        Assert.Equal(TimeSpan.FromMinutes(30).Ticks, runTime);
        Assert.NotNull(saved);
        Assert.Equal(3, saved!.Count);
        Assert.Equal(TimeSpan.FromMinutes(20).Ticks, saved.Last().StartPositionTicks);
    }

    [Fact]
    public async Task LockedChaptersSurviveACompleteRescan()
    {
        var (runTime, saved) = await ProbeThreePartBook(secondPartUnreadable: false, hasLockedChapters: true);
        Assert.Equal(TimeSpan.FromMinutes(30).Ticks, runTime);
        Assert.Null(saved);
    }

    [Fact]
    public async Task AnUnreadablePartLeavesTheBooksLengthAlone()
    {
        var (runTime, saved) = await ProbeThreePartBook(secondPartUnreadable: true);

        Assert.Equal(TimeSpan.FromMinutes(30).Ticks, runTime);
    }

    [Fact]
    public async Task AnUnreadablePartPublishesNoChapterTimeline()
    {
        var (_, saved) = await ProbeThreePartBook(secondPartUnreadable: true);

        Assert.Null(saved);
    }
}

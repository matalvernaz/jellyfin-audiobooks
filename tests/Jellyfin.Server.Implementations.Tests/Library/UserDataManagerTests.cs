using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using AudioBook = MediaBrowser.Controller.Entities.AudioBook;
using PodcastEpisode = MediaBrowser.Controller.Entities.Audio.PodcastEpisode;

namespace Jellyfin.Server.Implementations.Tests.Library;

public sealed class UserDataManagerTests : IDisposable
{
    private const long ThreeMinuteSongTicks = 3L * 60 * TimeSpan.TicksPerSecond;

    /// <summary>
    /// Runtime of a real book from the library. It does not land on a whole
    /// millisecond, and neither do 3,143 of the 3,215 audiobooks measured
    /// alongside it, so this is the ordinary case rather than an edge one.
    /// </summary>
    private const long BookRuntimeTicks = 441240671200;

    /// <summary>
    /// The same runtime as a client measuring in whole milliseconds reports it.
    /// </summary>
    private const long BookRuntimeAtMillisecondPrecision = 441240670000;

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<JellyfinDbContext> _dbOptions;
    private readonly ServerConfiguration _configuration;
    private readonly UserDataManager _userDataManager;
    private readonly User _user;

    public UserDataManagerTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>()
            .UseSqlite(_connection)
            .Options;

        using (var ctx = CreateDbContext())
        {
            ctx.Database.EnsureCreated();
        }

        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContext()).Returns(CreateDbContext);

        _configuration = new ServerConfiguration();
        var config = new Mock<IServerConfigurationManager>();
        config.SetupGet(c => c.Configuration).Returns(_configuration);

        _userDataManager = new UserDataManager(config.Object, factory.Object);
        _user = new User("user", "auth-provider", "reset-provider")
        {
            Id = Guid.NewGuid()
        };
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    private JellyfinDbContext CreateDbContext()
    {
        return new JellyfinDbContext(
            _dbOptions,
            NullLogger<JellyfinDbContext>.Instance,
            new SqliteDatabaseProvider(null!, NullLogger<SqliteDatabaseProvider>.Instance),
            new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));
    }

    private static UserDataManager CreateManager(int minAudioResumePct = 10, int maxAudioResumePct = 90)
    {
        var config = new ServerConfiguration
        {
            MinAudioResumePct = minAudioResumePct,
            MaxAudioResumePct = maxAudioResumePct
        };
        var configManager = new Mock<IServerConfigurationManager>();
        configManager.Setup(m => m.Configuration).Returns(config);

        return new UserDataManager(
            configManager.Object,
            Mock.Of<IDbContextFactory<JellyfinDbContext>>());
    }

    private static long PercentToTicks(long runtimeTicks, int pct)
        => (long)(runtimeTicks * (pct / 100.0));

    private AudioBook CreateAudioBook()
    {
        // GetUserDataKeys(): ["Author-Series-0001Book Title", "<item id N>"]
        return new AudioBook
        {
            Id = Guid.NewGuid(),
            Name = "Book Title",
            Album = "Series",
            AlbumArtists = new[] { "Author" },
            IndexNumber = 1
        };
    }

    private UserData CreateUserDataRow(AudioBook item, string key, long positionTicks)
    {
        return new UserData
        {
            ItemId = item.Id,
            Item = null,
            UserId = _user.Id,
            User = null,
            CustomDataKey = key,
            PlaybackPositionTicks = positionTicks
        };
    }

    [Theory]
    [InlineData(0, false)] // not started
    [InlineData(5, false)] // skipped, not played
    [InlineData(9, false)] // skipped, not played
    [InlineData(10, true)] // partially played
    [InlineData(50, true)] // partially played
    [InlineData(90, true)] // partially played
    [InlineData(91, false)] // fully played, flag cleared
    [InlineData(100, false)] // fully played, flag cleared
    public void UpdatePlayState_Audio_SetsPartiallyPlayedCorrectly(int positionPct, bool expectedPartiallyPlayed)
    {
        var manager = CreateManager(minAudioResumePct: 10, maxAudioResumePct: 90);
        var item = new Audio { RunTimeTicks = ThreeMinuteSongTicks };
        var data = new UserItemData { Key = string.Empty };

        manager.UpdatePlayState(item, data, PercentToTicks(ThreeMinuteSongTicks, positionPct));

        Assert.Equal(expectedPartiallyPlayed, data.PartiallyPlayed);
    }

    [Fact]
    public void UpdatePlayState_Audio_FullyPlayed_ClearsPartiallyPlayed()
    {
        var manager = CreateManager();
        var item = new Audio { RunTimeTicks = ThreeMinuteSongTicks };
        var data = new UserItemData { Key = string.Empty, PartiallyPlayed = true };

        manager.UpdatePlayState(item, data, PercentToTicks(ThreeMinuteSongTicks, 95));

        Assert.False(data.PartiallyPlayed);
        Assert.True(data.Played);
    }

    [Fact]
    public void UpdatePlayState_AudioBook_PartiallyPlayedIsNeverSet()
    {
        var manager = CreateManager(minAudioResumePct: 80, maxAudioResumePct: 95);

        const long sixtyMinuteTicks = 60L * 60 * TimeSpan.TicksPerSecond;
        var thirtyMinuteTicks = 30L * 60 * TimeSpan.TicksPerSecond;

        var item = new AudioBook { RunTimeTicks = sixtyMinuteTicks };
        var data = new UserItemData { Key = string.Empty };

        manager.UpdatePlayState(item, data, thirtyMinuteTicks);

        Assert.False(data.PartiallyPlayed);
    }

    [Theory]
    [InlineData(0, false)] // not started
    [InlineData(5, false)] // not played
    [InlineData(9, false)] // not played
    [InlineData(10, false)] // partially played
    [InlineData(50, false)] // partially played
    [InlineData(90, false)] // partially played
    [InlineData(91, true)] // fully played
    [InlineData(100, true)] // fully played
    public void UpdatePlayState_Audio_ReturnsExpectedCompletion(int positionPct, bool expectedCompletion)
    {
        var manager = CreateManager(minAudioResumePct: 10, maxAudioResumePct: 90);
        var item = new Audio { RunTimeTicks = ThreeMinuteSongTicks };
        var data = new UserItemData { Key = string.Empty };
        var result = manager.UpdatePlayState(item, data, PercentToTicks(ThreeMinuteSongTicks, positionPct));
        Assert.Equal(expectedCompletion, result);
        Assert.Equal(expectedCompletion, data.Played);
    }

    [Fact]
    public void UpdatePlayState_Audio_FullyPlayed_ResetsPositionToZero()
    {
        var manager = CreateManager();
        var item = new Audio { RunTimeTicks = ThreeMinuteSongTicks };
        var data = new UserItemData { Key = string.Empty };

        manager.UpdatePlayState(item, data, PercentToTicks(ThreeMinuteSongTicks, 95));

        Assert.Equal(0, data.PlaybackPositionTicks);
        Assert.True(data.Played);
    }

    [Fact]
    public void UpdatePlayState_Audio_NeverSetsSkipCount()
    {
        var manager = CreateManager();
        var item = new Audio { RunTimeTicks = ThreeMinuteSongTicks };
        var data = new UserItemData { Key = string.Empty, SkipCount = 3 };

        manager.UpdatePlayState(item, data, PercentToTicks(ThreeMinuteSongTicks, 2));

        Assert.Equal(3, data.SkipCount); // unchanged
    }

    [Fact]
    public void UpdatePlayState_AudioBook_IsNotAffectedByAudioThresholds()
    {
        var manager = CreateManager(minAudioResumePct: 80, maxAudioResumePct: 95);

        const long sixtyMinuteTicks = 60L * 60 * TimeSpan.TicksPerSecond;
        var thirtyMinuteTicks = 30L * 60 * TimeSpan.TicksPerSecond;

        var item = new AudioBook { RunTimeTicks = sixtyMinuteTicks };
        var data = new UserItemData { Key = string.Empty };

        var result = manager.UpdatePlayState(item, data, thirtyMinuteTicks);

        Assert.False(result);
        Assert.False(data.Played);
        Assert.Equal(thirtyMinuteTicks, data.PlaybackPositionTicks);
        Assert.Equal(0, data.SkipCount);
    }

    [Fact]
    public void GetUserData_RowsUnderCurrentAndRetiredKeys_PrefersCurrentKeyRow()
    {
        var item = CreateAudioBook();
        var currentKey = item.GetUserDataKeys()[0];

        // the retired-key row comes first to ensure selection is by key, not row order
        item.UserData = new List<UserData>
        {
            CreateUserDataRow(item, "Author-Old Album-0001Old File Name", 111),
            CreateUserDataRow(item, currentKey, 222)
        };

        var userData = _userDataManager.GetUserData(_user, item);

        Assert.NotNull(userData);
        Assert.Equal(currentKey, userData.Key);
        Assert.Equal(222, userData.PlaybackPositionTicks);
    }

    [Fact]
    public void GetUserData_NoPrimaryKeyRow_UsesNextCurrentKeyRow()
    {
        var item = CreateAudioBook();
        var idKey = item.Id.ToString();

        item.UserData = new List<UserData>
        {
            CreateUserDataRow(item, "Author-Old Album-0001Old File Name", 111),
            CreateUserDataRow(item, idKey, 333)
        };

        var userData = _userDataManager.GetUserData(_user, item);

        Assert.NotNull(userData);
        Assert.Equal(idKey, userData.Key);
        Assert.Equal(333, userData.PlaybackPositionTicks);
    }

    [Fact]
    public void GetUserData_OnlyRetiredKeyRows_ReturnsRetiredKeyRow()
    {
        var item = CreateAudioBook();

        item.UserData = new List<UserData>
        {
            CreateUserDataRow(item, "Author-Old Album-0001Old File Name", 111)
        };

        var userData = _userDataManager.GetUserData(_user, item);

        Assert.NotNull(userData);
        Assert.Equal(111, userData.PlaybackPositionTicks);
    }

    [Fact]
    public void GetUserData_NoRows_ReturnsDefaultWithPrimaryKey()
    {
        var item = CreateAudioBook();
        item.UserData = new List<UserData>();

        var userData = _userDataManager.GetUserData(_user, item);

        Assert.NotNull(userData);
        Assert.Equal(item.GetUserDataKeys()[0], userData.Key);
        Assert.Equal(0, userData.PlaybackPositionTicks);
    }

    [Fact]
    public void GetUserData_RowsForOtherUsers_AreIgnored()
    {
        var item = CreateAudioBook();
        var currentKey = item.GetUserDataKeys()[0];

        var otherUserRow = CreateUserDataRow(item, currentKey, 999);
        otherUserRow.UserId = Guid.NewGuid();

        item.UserData = new List<UserData>
        {
            otherUserRow,
            CreateUserDataRow(item, currentKey, 222)
        };

        var userData = _userDataManager.GetUserData(_user, item);

        Assert.NotNull(userData);
        Assert.Equal(222, userData.PlaybackPositionTicks);
    }

    [Fact]
    public void GetUserDataBatch_DatabaseFallback_ResolvesRowsByKeyOrder()
    {
        // no preloaded navigation data, so the batch takes the database fallback
        var fossilItem = CreateAudioBook();
        var retiredItem = CreateAudioBook();

        using (var ctx = CreateDbContext())
        {
            ctx.Users.Add(_user);
            ctx.BaseItems.Add(new BaseItemEntity { Id = fossilItem.Id, Type = typeof(AudioBook).FullName! });
            ctx.BaseItems.Add(new BaseItemEntity { Id = retiredItem.Id, Type = typeof(AudioBook).FullName! });

            // the stale id-key row is inserted first so selection by row order would return it
            ctx.UserData.AddRange(
                CreateUserDataRow(fossilItem, "Author-Series-0001Book Title", 111),
                CreateUserDataRow(fossilItem, fossilItem.GetUserDataKeys()[0], 222),
                CreateUserDataRow(retiredItem, "Author-Old Album-0001Old File Name", 333));
            ctx.SaveChanges();
        }

        var result = _userDataManager.GetUserDataBatch([fossilItem, retiredItem], _user);

        Assert.Equal(222, result[fossilItem.Id].PlaybackPositionTicks);
        Assert.Equal(333, result[retiredItem.Id].PlaybackPositionTicks);
    }

    [Fact]
    public void SaveUserData_RowUnderRetiredKey_IsKeptInAgreement()
    {
        var item = CreateAudioBook();

        using (var ctx = CreateDbContext())
        {
            ctx.Users.Add(_user);
            ctx.BaseItems.Add(new BaseItemEntity { Id = item.Id, Type = typeof(AudioBook).FullName! });
            ctx.UserData.Add(CreateUserDataRow(item, "Author-Old Album-0001Old File Name", 111));
            ctx.SaveChanges();
        }

        _userDataManager.SaveUserData(
            _user,
            item,
            new UserItemData { Key = item.GetUserDataKeys()[0], Played = true },
            UserDataSaveReason.UpdateUserRating,
            CancellationToken.None);

        using (var ctx = CreateDbContext())
        {
            var rows = ctx.UserData.Where(e => e.ItemId.Equals(item.Id)).ToList();

            // The retired-key row is what a re-added item reattaches by, so it survives, but it must
            // not keep a playback position that holds the item in Continue Watching.
            Assert.Equal(
                item.GetUserDataKeys().Append("Author-Old Album-0001Old File Name").OrderBy(e => e, StringComparer.Ordinal),
                rows.Select(e => e.CustomDataKey).OrderBy(e => e, StringComparer.Ordinal));
            Assert.All(rows, row =>
            {
                Assert.True(row.Played);
                Assert.Equal(0, row.PlaybackPositionTicks);
            });
        }
    }

    [Fact]
    public void GetUserData_NullUser_ThrowsArgumentNullException()
    {
        var item = CreateAudioBook();
        Assert.Throws<ArgumentNullException>(() => _userDataManager.GetUserData(null!, item));
    }

    [Fact]
    public void SaveUserData_AudioPlayAndSkipFields_ArePersisted()
    {
        var item = CreateAudioBook();
        var currentKey = item.GetUserDataKeys()[0];
        var skippedDate = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        using (var ctx = CreateDbContext())
        {
            ctx.Users.Add(_user);
            ctx.BaseItems.Add(new BaseItemEntity { Id = item.Id, Type = typeof(AudioBook).FullName! });
            ctx.SaveChanges();
        }

        _userDataManager.SaveUserData(
            _user,
            item,
            new UserItemData
            {
                Key = currentKey,
                PartiallyPlayed = true,
                SkipCount = 3,
                LastSkippedDate = skippedDate
            },
            UserDataSaveReason.UpdateUserRating,
            CancellationToken.None);

        using (var ctx = CreateDbContext())
        {
            var row = ctx.UserData.Single(e => e.ItemId.Equals(item.Id) && e.CustomDataKey == currentKey);

            Assert.True(row.PartiallyPlayed);
            Assert.Equal(3, row.SkipCount);
            Assert.Equal(skippedDate, row.LastSkippedDate);
        }
    }

    [Fact]
    public void SaveUserData_AudioPlayAndSkipFields_AreSyncedToRetiredKeyRows()
    {
        var item = CreateAudioBook();
        var retiredKey = "Author-Old Album-0001Old File Name";
        var skippedDate = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        using (var ctx = CreateDbContext())
        {
            ctx.Users.Add(_user);
            ctx.BaseItems.Add(new BaseItemEntity { Id = item.Id, Type = typeof(AudioBook).FullName! });
            ctx.UserData.Add(CreateUserDataRow(item, retiredKey, 0));
            ctx.SaveChanges();
        }

        _userDataManager.SaveUserData(
            _user,
            item,
            new UserItemData
            {
                Key = item.GetUserDataKeys()[0],
                PartiallyPlayed = true,
                SkipCount = 3,
                LastSkippedDate = skippedDate
            },
            UserDataSaveReason.UpdateUserRating,
            CancellationToken.None);

        using (var ctx = CreateDbContext())
        {
            var retiredRow = ctx.UserData.Single(e => e.ItemId.Equals(item.Id) && e.CustomDataKey == retiredKey);

            Assert.True(retiredRow.PartiallyPlayed);
            Assert.Equal(3, retiredRow.SkipCount);
            Assert.Equal(skippedDate, retiredRow.LastSkippedDate);
        }
    }

    [Fact]
    public void MetadataChangesCannotReviveAnOldListeningPosition()
    {
        var item = CreateAudioBook();
        var key = Assert.Single(item.GetUserDataKeys());
        item.UserData = new List<UserData>
        {
            CreateUserDataRow(item, "Author-Series-0001Book Title", 111),
            CreateUserDataRow(item, key, 222)
        };
        item.Name = "Repaired title";
        item.IndexNumber = 2;
        Assert.Equal(key, Assert.Single(item.GetUserDataKeys()));
        var observed = _userDataManager.GetUserData(_user, item);
        Assert.NotNull(observed);
        Assert.Equal(222, observed.PlaybackPositionTicks);
    }

    [Fact]
    public void ABookWithUnknownRuntimeKeepsItsReportedPosition()
    {
        var item = CreateAudioBook();
        var data = new MediaBrowser.Controller.Entities.UserItemData { Key = item.Id.ToString() };
        var position = TimeSpan.FromMinutes(12).Ticks;
        Assert.False(_userDataManager.UpdatePlayState(item, data, position));
        Assert.False(data.Played);
        Assert.Equal(position, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UpdatePlayState_AudioBookEndReportedInWholeMilliseconds_MarksPlayed()
    {
        _configuration.MaxAudiobookResume = 0;
        var (item, data) = CreateAudioBookWithRuntime();

        _userDataManager.UpdatePlayState(item, data, BookRuntimeAtMillisecondPrecision);

        Assert.True(data.Played);
        Assert.Equal(0L, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UpdatePlayState_AudioBookMinutesFromEnd_KeepsPositionWithNoEndWindow()
    {
        _configuration.MaxAudiobookResume = 0;
        var (item, data) = CreateAudioBookWithRuntime();
        var threeMinutesFromEnd = BookRuntimeTicks - (3 * TimeSpan.TicksPerMinute);

        _userDataManager.UpdatePlayState(item, data, threeMinutesFromEnd);

        Assert.False(data.Played);
        Assert.Equal(threeMinutesFromEnd, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UpdatePlayState_AudioBookMinutesFromEnd_DiscardsPositionUnderTheDefaultEndWindow()
    {
        // Pins the stock behaviour this server's configuration turns off: a
        // five-minute window at the end that calls a book finished and throws
        // the resume point away with it.
        var (item, data) = CreateAudioBookWithRuntime();

        _userDataManager.UpdatePlayState(item, data, BookRuntimeTicks - (3 * TimeSpan.TicksPerMinute));

        Assert.True(data.Played);
        Assert.Equal(0L, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UpdatePlayState_AudioBookInsideOpeningWindow_DiscardsPositionUnplayed()
    {
        _configuration.MaxAudiobookResume = 0;
        var (item, data) = CreateAudioBookWithRuntime();

        _userDataManager.UpdatePlayState(item, data, 4 * TimeSpan.TicksPerMinute);

        Assert.False(data.Played);
        Assert.Equal(0L, data.PlaybackPositionTicks);
    }

    /// <summary>An hour-long episode stopped in its third minute keeps its place; under the film rules it lost it.</summary>
    [Fact]
    public void UpdatePlayState_PodcastEpisodeEarlyOn_KeepsItsPlace()
    {
        var (item, data) = CreatePodcastEpisodeWithRuntime(TimeSpan.FromHours(1));
        var twoMinutes = 2 * TimeSpan.TicksPerMinute;

        Assert.False(_userDataManager.UpdatePlayState(item, data, twoMinutes));

        Assert.False(data.Played);
        Assert.Equal(twoMinutes, data.PlaybackPositionTicks);
    }

    /// <summary>Six minutes before the end is not the end; under the film rules (90%) it was.</summary>
    [Fact]
    public void UpdatePlayState_PodcastEpisodeMinutesFromEnd_KeepsItsPlace()
    {
        var (item, data) = CreatePodcastEpisodeWithRuntime(TimeSpan.FromHours(1));
        var sixMinutesFromEnd = item.RunTimeTicks!.Value - (6 * TimeSpan.TicksPerMinute);

        Assert.False(_userDataManager.UpdatePlayState(item, data, sixMinutesFromEnd));

        Assert.False(data.Played);
        Assert.Equal(sixMinutesFromEnd, data.PlaybackPositionTicks);
    }

    /// <summary>A four-minute episode is not played the moment it starts; under the film rules anything under five minutes was.</summary>
    [Fact]
    public void UpdatePlayState_ShortPodcastEpisode_IsNotPlayedAtItsStart()
    {
        var (item, data) = CreatePodcastEpisodeWithRuntime(TimeSpan.FromMinutes(4));
        var halfAMinute = 30 * TimeSpan.TicksPerSecond;

        Assert.False(_userDataManager.UpdatePlayState(item, data, halfAMinute));

        Assert.False(data.Played);
        Assert.Equal(halfAMinute, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UpdatePlayState_PodcastEpisodeInsideTheOutro_IsPlayed()
    {
        var (item, data) = CreatePodcastEpisodeWithRuntime(TimeSpan.FromHours(1));

        Assert.True(_userDataManager.UpdatePlayState(item, data, item.RunTimeTicks!.Value - (45 * TimeSpan.TicksPerSecond)));

        Assert.True(data.Played);
        Assert.Equal(0L, data.PlaybackPositionTicks);
    }

    [Fact]
    public void UpdatePlayState_PodcastEpisodeFirstSeconds_AreNotAPlace()
    {
        var (item, data) = CreatePodcastEpisodeWithRuntime(TimeSpan.FromHours(1));

        Assert.False(_userDataManager.UpdatePlayState(item, data, 10 * TimeSpan.TicksPerSecond));

        Assert.False(data.Played);
        Assert.Equal(0L, data.PlaybackPositionTicks);
    }

    /// <summary>The windows are the server's to set, in seconds.</summary>
    [Fact]
    public void UpdatePlayState_PodcastWindows_FollowTheConfiguration()
    {
        _configuration.MinPodcastResumeSeconds = 0;
        _configuration.MaxPodcastResumeSeconds = 600;
        var (item, data) = CreatePodcastEpisodeWithRuntime(TimeSpan.FromHours(1));

        Assert.False(_userDataManager.UpdatePlayState(item, data, 5 * TimeSpan.TicksPerSecond));
        Assert.Equal(5 * TimeSpan.TicksPerSecond, data.PlaybackPositionTicks);

        Assert.True(_userDataManager.UpdatePlayState(item, data, item.RunTimeTicks!.Value - (9 * TimeSpan.TicksPerMinute)));
        Assert.True(data.Played);
    }

    private (PodcastEpisode Item, UserItemData Data) CreatePodcastEpisodeWithRuntime(TimeSpan runtime)
    {
        var item = new PodcastEpisode
        {
            Id = Guid.NewGuid(),
            Name = "Episode",
            RunTimeTicks = runtime.Ticks
        };
        return (item, new UserItemData { Key = item.GetUserDataKeys()[0] });
    }

    private (AudioBook Item, UserItemData Data) CreateAudioBookWithRuntime()
    {
        var item = CreateAudioBook();
        item.RunTimeTicks = BookRuntimeTicks;
        return (item, new UserItemData { Key = item.GetUserDataKeys()[0] });
    }
}

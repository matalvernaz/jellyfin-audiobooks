using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.SessionManager;

/// <summary>
/// What a player's reports may do to the data kept for its user, with a real database behind them. The session keeps the
/// copy of the book it started with, while every other request loads its own.
/// </summary>
public sealed class UserDataDuringPlaybackTests : IAsyncDisposable
{
    private const double Rating = 8;

    private static readonly long _placeTicks = TimeSpan.FromHours(1).Ticks;

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<JellyfinDbContext> _dbOptions;
    private readonly UserDataManager _userDataManager;
    private readonly Emby.Server.Implementations.Session.SessionManager _sessionManager;
    private readonly User _user = new("user", "auth-provider", "reset-provider") { Id = Guid.NewGuid() };
    private readonly Guid _bookId = Guid.NewGuid();
    private readonly Guid _otherBookId = Guid.NewGuid();
    private string? _sessionId;
    private long? _announcedStopTicks;
    private DtoOptions? _playingItemOptions;

    public UserDataDuringPlaybackTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>().UseSqlite(_connection).Options;

        using (var context = CreateDbContext())
        {
            context.Database.EnsureCreated();
            context.Users.Add(_user);
            context.BaseItems.Add(new BaseItemEntity { Id = _bookId, Type = typeof(AudioBook).FullName! });
            context.BaseItems.Add(new BaseItemEntity { Id = _otherBookId, Type = typeof(AudioBook).FullName! });
            context.SaveChanges();
        }

        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContext()).Returns(CreateDbContext);
        var config = Mock.Of<IServerConfigurationManager>(c => c.Configuration == new ServerConfiguration());
        _userDataManager = new UserDataManager(config, factory.Object);

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetItemById(It.IsAny<Guid>())).Returns<Guid>(LoadBook);
        var dtoService = new Mock<IDtoService>();
        dtoService
            .Setup(d => d.GetBaseItemDto(It.IsAny<BaseItem>(), It.IsAny<DtoOptions>(), It.IsAny<User?>(), It.IsAny<BaseItem?>()))
            .Callback<BaseItem, DtoOptions, User?, BaseItem?>((_, options, _, _) => _playingItemOptions = options)
            .Returns<BaseItem, DtoOptions, User?, BaseItem?>((item, _, _, _) => new BaseItemDto { Id = item.Id, Name = item.Name });
        var eventManager = new Mock<IEventManager>();
        eventManager
            .Setup(e => e.PublishAsync(It.IsAny<PlaybackStopEventArgs>()))
            .Callback<PlaybackStopEventArgs>(stop => _announcedStopTicks = stop.PlaybackPositionTicks)
            .Returns(Task.CompletedTask);

        _sessionManager = new Emby.Server.Implementations.Session.SessionManager(
            NullLogger<Emby.Server.Implementations.Session.SessionManager>.Instance,
            eventManager.Object,
            _userDataManager,
            config,
            libraryManager.Object,
            Mock.Of<IUserManager>(u => u.GetUserById(_user.Id) == _user),
            Mock.Of<IMusicManager>(),
            dtoService.Object,
            Mock.Of<IImageProcessor>(),
            Mock.Of<IServerApplicationHost>(),
            Mock.Of<IDeviceManager>(),
            Mock.Of<IMediaSourceManager>(),
            Mock.Of<IHostApplicationLifetime>());
    }

    public async ValueTask DisposeAsync()
    {
        await _sessionManager.DisposeAsync();
        await _connection.DisposeAsync();
    }

    /// <summary>A session's playing item is read by other people, so it is built for them and not for whoever pressed Play.</summary>
    [Fact]
    public async Task ThePlayingItemIsBuiltForOthersToRead()
    {
        await ReportStart();

        Assert.True(_playingItemOptions?.SharedWithOthers);
    }

    [Fact]
    public Task MarksMadeWhilePlaying_SurviveProgress()
        => AssertMarksSurvive(() => ReportProgress(_placeTicks));

    [Fact]
    public Task MarksMadeWhilePlaying_SurviveTheStop()
        => AssertMarksSurvive(() => ReportStop(_bookId, _placeTicks));

    [Fact]
    public Task MarksMadeWhilePlaying_SurviveStartingAgain()
        => AssertMarksSurvive(ReportStart);

    /// <summary>The player cleared its position before it said it had stopped.</summary>
    [Fact]
    public async Task StopReportedAtZero_KeepsTheLastPlaceReported()
    {
        await ReportStart();
        await ReportProgress(_placeTicks);

        await ReportStop(_bookId, 0);

        Assert.Equal(_placeTicks, Saved(_bookId).PlaybackPositionTicks);
        Assert.Equal(_placeTicks, _announcedStopTicks);
    }

    [Fact]
    public async Task StopAtZeroAfterGoingBackToTheBeginning_IsHeard()
    {
        await ReportStart();
        await ReportProgress(_placeTicks);
        await ReportProgress(0);

        await ReportStop(_bookId, 0);

        Assert.Equal(0, Saved(_bookId).PlaybackPositionTicks);
    }

    [Fact]
    public async Task StopAtZeroOfAnotherBook_DoesNotGetThisOnesPlace()
    {
        await ReportStart();
        await ReportProgress(_placeTicks);

        await ReportStop(_otherBookId, 0);

        Assert.Equal(0, Saved(_otherBookId).PlaybackPositionTicks);
        Assert.Equal(_placeTicks, Saved(_bookId).PlaybackPositionTicks);
    }

    private async Task AssertMarksSurvive(Func<Task> report)
    {
        await ReportStart();
        RateThroughAnotherCopy();

        await report();

        var saved = Saved(_bookId);
        Assert.True(saved.IsFavorite);
        Assert.Equal(Rating, saved.Rating);
    }

    private async Task ReportStart()
        => await _sessionManager.OnPlaybackStart(new PlaybackStartInfo { SessionId = await SessionId(), ItemId = _bookId, PositionTicks = 0 });

    private async Task ReportProgress(long positionTicks)
        => await _sessionManager.OnPlaybackProgress(new PlaybackProgressInfo { SessionId = await SessionId(), ItemId = _bookId, PositionTicks = positionTicks });

    private async Task ReportStop(Guid bookId, long positionTicks)
        => await _sessionManager.OnPlaybackStopped(new PlaybackStopInfo { SessionId = await SessionId(), ItemId = bookId, PositionTicks = positionTicks });

    private async Task<string> SessionId()
        => _sessionId ??= (await _sessionManager.LogSessionActivity("Test Client", "1.0.0", "test-device", "Test Device", "127.0.0.1", _user)).Id;

    // What the favourite and rating requests do: load the book, with its user data, and save the change.
    private void RateThroughAnotherCopy()
    {
        var book = LoadBook(_bookId);
        var data = _userDataManager.GetUserData(_user, book)!;
        data.IsFavorite = true;
        data.Rating = Rating;
        _userDataManager.SaveUserData(_user, book, data, UserDataSaveReason.UpdateUserRating, CancellationToken.None);
    }

    private AudioBook LoadBook(Guid id)
    {
        using var context = CreateDbContext();
        return new AudioBook
        {
            Id = id,
            Name = "Book",
            RunTimeTicks = TimeSpan.FromHours(10).Ticks,
            UserData = context.UserData.Where(e => e.ItemId.Equals(id)).AsNoTracking().ToArray()
        };
    }

    private UserData Saved(Guid bookId)
    {
        using var context = CreateDbContext();
        return context.UserData.AsNoTracking().Single(e => e.ItemId.Equals(bookId) && e.UserId.Equals(_user.Id));
    }

    private JellyfinDbContext CreateDbContext()
        => new(
            _dbOptions,
            NullLogger<JellyfinDbContext>.Instance,
            new SqliteDatabaseProvider(null!, NullLogger<SqliteDatabaseProvider>.Instance),
            new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Providers.Tests.Podcasts;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LibraryNotices;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.LibraryNotices;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.LibraryNotices
{
    /// <summary>
    /// Who is told what about the library (the notifications plan, Part 4, 2026-10-31), against a library that behaves
    /// the awkward way a real one does: an upgrade or a re-scan makes a new item for something it already had, a rebuilt
    /// show comes back as a new item under a new spelling, a file can hold two episodes, a special has no number, a
    /// book's later parts are items of their own, details arrive after the item does, and some people cannot see some
    /// things.
    /// </summary>
    public sealed class LibraryNoticeServiceTests : IDisposable
    {
        private static readonly DateTime _start = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "librarynotices-" + Guid.NewGuid().ToString("N"));
        private readonly ManualClock _clock = new(_start);
        private readonly List<BaseItem> _library = new();
        private readonly HashSet<(Guid User, Guid Item)> _hidden = new();
        private readonly Dictionary<(Guid User, Guid Item), UserItemData> _data = new();
        private readonly List<User> _users = new();
        private readonly ConcurrentQueue<(Guid User, ItemNotice Notice)> _sent = new();
        private readonly ConcurrentQueue<string> _lines = new();
        private readonly Mock<ILibraryManager> _libraryManager = new();
        private readonly Mock<IPodcastPush> _push = new();
        private readonly List<LibraryNoticeService> _services = new();
        private int _failingReads;

        public LibraryNoticeServiceTests()
        {
            Directory.CreateDirectory(_folder);
            Alice = AddUser("alice");
            Bob = AddUser("bob");
            Carol = AddUser("carol");
            Bluey = AddShow("Bluey", 2018, tvdb: "353546");
            BlueyEpisodes = Enumerable.Range(1, 3).Select(number => AddEpisode(Bluey, 1, number, "Episode " + number)).ToList();
            Dune = AddFilm("Dune", "438631");
            HailMary = AddBook("Project Hail Mary", "B08G9PRS1K");

            _libraryManager.Setup(x => x.GetItemIds(It.IsAny<InternalItemsQuery>())).Returns<InternalItemsQuery>(query =>
            {
                if (_failingReads > 0)
                {
                    _failingReads--;
                    throw new IOException("the database is busy");
                }

                return _library
                    .Where(item => query.IncludeItemTypes.Contains(item.GetBaseItemKind()) && !(query.IsVirtualItem == false && item.IsVirtualItem))
                    .Select(item => item.Id)
                    .ToList();
            });
            _libraryManager.Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>())).Returns<InternalItemsQuery>(query =>
            {
                if (query.ItemIds.Length > 0)
                {
                    return _library.Where(item => query.ItemIds.Contains(item.Id)).ToList();
                }

                // A show's episodes as one user sees them, for whether they are watching it; or the one with a season and
                // number, for what is there now of an episode that waited for a hold.
                return _library
                    .OfType<Episode>()
                    .Where(episode => query.AncestorIds.Contains(episode.SeriesId))
                    .Where(episode => query.ParentIndexNumber is null || episode.ParentIndexNumber == query.ParentIndexNumber)
                    .Where(episode => query.IndexNumber is null || episode.IndexNumber == query.IndexNumber)
                    .Where(episode => query.User is null || !_hidden.Contains((query.User.Id, episode.Id)))
                    .Cast<BaseItem>()
                    .ToList();
            });
            _libraryManager.Setup(x => x.GetItemById(It.IsAny<Guid>())).Returns<Guid>(id => _library.FirstOrDefault(item => item.Id.Equals(id)));
            _libraryManager.Setup(x => x.FindByPath(It.IsAny<string>(), It.IsAny<bool?>()))
                .Returns<string, bool?>((path, _) => _library.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.Ordinal)));
            _libraryManager.Setup(x => x.GetItemById<BaseItem>(It.IsAny<Guid>(), It.IsAny<User?>()))
                .Returns<Guid, User?>((id, user) => user is not null && _hidden.Contains((user.Id, id)) ? null : _library.FirstOrDefault(item => item.Id.Equals(id)));

            _push.Setup(x => x.IsAvailable).Returns(true);
            _push.Setup(x => x.SendItemNoticeAsync(It.IsAny<Guid>(), It.IsAny<ItemNotice>(), It.IsAny<CancellationToken>()))
                .Returns<Guid, ItemNotice, CancellationToken>((user, notice, _) =>
                {
                    _sent.Enqueue((user, notice));
                    return Task.FromResult<PushNoticeResult?>(new PushNoticeResult { Sent = 1 });
                });
        }

        private User Alice { get; }

        private User Bob { get; }

        private User Carol { get; }

        private Series Bluey { get; }

        private List<Episode> BlueyEpisodes { get; }

        private Movie Dune { get; }

        private AudioBook HailMary { get; }

        private LibraryNoticeConfiguration Configuration { get; set; } = new() { Mode = LibraryNoticeMode.On };

        private static LibraryPushSwitchesUpdate AllOn => new() { Episodes = true, Films = true, Shows = true, Books = true, Described = true };

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        public void Dispose()
        {
            foreach (var service in _services)
            {
                service.Dispose();
            }

            Directory.Delete(_folder, true);
        }

        private IReadOnlyList<ItemNotice> SentTo(User user) => _sent.Where(sent => sent.User.Equals(user.Id)).Select(sent => sent.Notice).ToList();

        private LibraryNoticeService Service()
        {
            var users = new Mock<IUserManager>();
            users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => _users.FirstOrDefault(user => user.Id.Equals(id)));

            // As the real one does (UserManager.GetUserById).
            users.Setup(x => x.GetUserById(Guid.Empty)).Throws(new ArgumentException("Guid can't be empty", "id"));
            var userData = new Mock<IUserDataManager>();
            userData.Setup(x => x.GetUserDataBatch(It.IsAny<IReadOnlyList<BaseItem>>(), It.IsAny<User>()))
                .Returns<IReadOnlyList<BaseItem>, User>((items, user) => items.ToDictionary(
                    item => item.Id,
                    item => _data.TryGetValue((user.Id, item.Id), out var data) ? data : new UserItemData { Key = item.Id.ToString("N") }));
            var configuration = new Mock<IServerConfigurationManager>();
            configuration.Setup(x => x.GetConfiguration(LibraryNoticeConfigurationStore.StoreKey)).Returns(() => Configuration);
            var service = new LibraryNoticeService(
                _libraryManager.Object,
                users.Object,
                userData.Object,
                configuration.Object,
                _push.Object,
                new LinesLogger(_lines),
                Path.Combine(_folder, LibraryKnownStore.FileName),
                Path.Combine(_folder, LibraryPushStore.FileName),
                _clock);
            _services.Add(service);
            return service;
        }

        private User AddUser(string name)
        {
            var user = new User(name, "auth-provider", "reset-provider");
            _users.Add(user);
            return user;
        }

        private Series AddShow(string name, int year, string? tvdb = null)
        {
            var show = new Series { Id = Guid.NewGuid(), Name = name, ProductionYear = year, DateCreated = _start.AddDays(-30), DateLastRefreshed = _start.AddDays(-30) };
            if (tvdb is not null)
            {
                show.SetProviderId(MetadataProvider.Tvdb, tvdb);
            }

            _library.Add(show);
            return show;
        }

        private Episode AddEpisode(Series show, int? season, int? number, string name, int? last = null, int releasedDaysAgo = 1)
        {
            var episode = new Episode
            {
                Id = Guid.NewGuid(),
                Name = name,
                SeriesId = show.Id,
                ParentIndexNumber = season,
                IndexNumber = number,
                IndexNumberEnd = last,
                PremiereDate = _clock.GetUtcNow().UtcDateTime.AddDays(-releasedDaysAgo),
                DateCreated = _clock.GetUtcNow().UtcDateTime,
                DateLastRefreshed = _clock.GetUtcNow().UtcDateTime,
            };
            _library.Add(episode);
            return episode;
        }

        private Movie AddFilm(string name, string tmdb)
        {
            var film = new Movie { Id = Guid.NewGuid(), Name = name, DateCreated = _clock.GetUtcNow().UtcDateTime, DateLastRefreshed = _clock.GetUtcNow().UtcDateTime };
            film.SetProviderId(MetadataProvider.Tmdb, tmdb);
            _library.Add(film);
            return film;
        }

        private AudioBook AddBook(string name, string asin)
        {
            var book = new AudioBook { Id = Guid.NewGuid(), Name = name, DateCreated = _clock.GetUtcNow().UtcDateTime, DateLastRefreshed = _clock.GetUtcNow().UtcDateTime };
            book.SetProviderId("Audible", asin);
            _library.Add(book);
            return book;
        }

        private void Played(User user, BaseItem item, int daysAgo)
        {
            _data[(user.Id, item.Id)] = new UserItemData { Key = item.Id.ToString("N"), Played = true, PlayCount = 1, LastPlayedDate = _clock.GetUtcNow().UtcDateTime.AddDays(-daysAgo) };
        }

        private void Starred(User user, BaseItem item)
        {
            _data[(user.Id, item.Id)] = new UserItemData { Key = item.Id.ToString("N"), IsFavorite = true };
        }

        /// <summary>The first look: the record is filled from the library as it is, and nobody is told anything.</summary>
        private async Task<LibraryNoticeService> StartedAsync()
        {
            var service = Service();
            await service.LookAsync(Token);
            return service;
        }

        /// <summary>Lets the quiet period pass, then looks.</summary>
        private async Task QuietAsync(LibraryNoticeService service)
        {
            _clock.Advance(TimeSpan.FromMinutes(Configuration.QuietMinutes + 1));
            await service.LookAsync(Token);
        }

        /// <summary>
        /// What the library holds when the notices are switched on is known, silently, so the same things coming back as
        /// new items (a re-scan, an upgraded file) tell nobody anything, however much they want to hear.
        /// </summary>
        [Fact]
        public async Task NothingThatIsHereWhenSwitchedOnIsNews()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, AllOn);

            service.Heard(AddEpisode(Bluey, 1, 2, "Episode 2 (upgraded)"));
            service.Heard(AddFilm("Dune (2160p)", "438631"));
            service.Heard(AddBook("Project Hail Mary (unabridged)", "B08G9PRS1K"));
            await QuietAsync(service);

            Assert.Empty(_sent);
            Assert.Contains(_lines, line => line.Contains("weighed 3 item(s): 0 new to the library", StringComparison.Ordinal) && line.Contains("3 known already", StringComparison.Ordinal));
        }

        /// <summary>
        /// Somebody watching a show (they played an episode lately) hears of its new episode, once, naming it and opening
        /// it; somebody who never watched it hears nothing, though their switch is on too.
        /// </summary>
        [Fact]
        public async Task AWatcherHearsOfANewEpisodeAndANonWatcherDoesNot()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, AllOn);
            service.SetSwitches(Bob.Id, AllOn);

            var sign = AddEpisode(Bluey, 1, 4, "The Sign");
            service.Heard(sign);
            await QuietAsync(service);

            var notice = Assert.Single(SentTo(Alice));
            Assert.Equal(("Bluey", "Season 1, episode 4: The Sign", sign.Id), (notice.Title, notice.Body, notice.ItemId));
            Assert.Empty(SentTo(Bob));
        }

        /// <summary>A starred show is one being watched, played or not.</summary>
        [Fact]
        public async Task AStarredShowIsWatchedWithoutAPlay()
        {
            Starred(Bob, Bluey);
            var service = await StartedAsync();
            service.SetSwitches(Bob.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 4, "The Sign"));
            await QuietAsync(service);

            Assert.Equal("Bluey", Assert.Single(SentTo(Bob)).Title);
        }

        /// <summary>A play counts as watching only within the watching window (90 days unless set otherwise).</summary>
        /// <param name="daysAgo">How long ago Alice last played an episode.</param>
        /// <param name="told">Whether she hears of the new one.</param>
        [Theory]
        [InlineData(89, true)]
        [InlineData(91, false)]
        public async Task APlayCountsAsWatchingOnlyWithinTheWindow(int daysAgo, bool told)
        {
            Played(Alice, BlueyEpisodes[2], daysAgo);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 4, "The Sign"));
            await QuietAsync(service);

            Assert.Equal(told ? 1 : 0, SentTo(Alice).Count);
        }

        /// <summary>Only episodes the person has not played are told about.</summary>
        [Fact]
        public async Task OnlyUnplayedEpisodesAreTold()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            var seen = AddEpisode(Bluey, 1, 4, "Seen Elsewhere");
            var unseen = AddEpisode(Bluey, 1, 5, "Not Seen");
            Played(Alice, seen, 0);
            service.Heard(seen);
            service.Heard(unseen);
            await QuietAsync(service);

            var notice = Assert.Single(SentTo(Alice));
            Assert.Equal("Season 1, episode 5: Not Seen", notice.Body);
            Assert.Equal(unseen.Id, notice.ItemId);
        }

        /// <summary>
        /// A rebuilt show comes back as a new item under a new spelling, its episodes as new items with the numbers it
        /// had: known by its TVDB id, it is no new TV show and its episodes are no news, even to somebody watching it.
        /// </summary>
        [Fact]
        public async Task ARebuiltShowIsKnownByItsIdAndItsEpisodesByTheirNumbers()
        {
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, AllOn);
            var rebuilt = AddShow("Bluey (2018)", 2018, tvdb: "353546");
            Starred(Alice, rebuilt);

            service.Heard(rebuilt);
            foreach (var number in new[] { 1, 2, 3 })
            {
                service.Heard(AddEpisode(rebuilt, 1, number, "Episode " + number));
            }

            await QuietAsync(service);

            Assert.Empty(_sent);
        }

        /// <summary>A file holding several episodes is each of its numbers: one already here is not news, the others are.</summary>
        [Fact]
        public async Task AFileHoldingSeveralEpisodesCountsEachNumber()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 3, "Double A", last: 4));
            service.Heard(AddEpisode(Bluey, 1, 5, "Double B", last: 6));
            await QuietAsync(service);

            Assert.Equal("3 new episodes: Double A and Double B", Assert.Single(SentTo(Alice)).Body);
        }

        /// <summary>One file's two new numbers alone make two new episodes, and the label names the new number.</summary>
        [Fact]
        public async Task AFileWithOneNewNumberIsToldByThatNumber()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 3, "Three and Four", last: 4));
            await QuietAsync(service);

            Assert.Equal("Season 1, episode 4: Three and Four", Assert.Single(SentTo(Alice)).Body);
        }

        /// <summary>An episode with no number (a special, a misnamed file) is never told about: nothing knows it again.</summary>
        [Fact]
        public async Task AnEpisodeWithoutANumberIsNotToldAbout()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, AllOn);

            service.Heard(AddEpisode(Bluey, 1, null, "Behind the Scenes"));
            service.Heard(AddEpisode(Bluey, null, 9, "Unknown Season"));
            await QuietAsync(service);

            Assert.Empty(_sent);
            Assert.Contains(_lines, line => line.Contains("2 with nothing to know them by again", StringComparison.Ordinal));
        }

        /// <summary>A book's later parts are items of its own (they have an owner) and are never news, whatever they carry.</summary>
        [Fact]
        public async Task ABooksLaterPartsAreNeverNews()
        {
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Books = true });

            var messiah = AddBook("Dune Messiah", "B00B7NPRY8");
            var part = AddBook("Dune Messiah, part 2", "B0PART0002");
            part.OwnerId = messiah.Id;
            service.Heard(messiah);
            service.Heard(part);
            await QuietAsync(service);

            var notice = Assert.Single(SentTo(Alice));
            Assert.Equal(("New audiobook", "Dune Messiah", messiah.Id), (notice.Title, notice.Body, notice.ItemId));
            Assert.False(LibraryNoticeService.IsWeighed(part));
        }

        /// <summary>
        /// Up to three shows with new episodes at once, a notice for each; a fourth, and it is one summary (the number is
        /// the configuration's).
        /// </summary>
        [Fact]
        public async Task MoreThanThreeShowsAtOnceAreOneSummary()
        {
            var shows = new[] { Bluey, AddShow("Andor", 2022, tvdb: "393189"), AddShow("Severance", 2022, tvdb: "371980"), AddShow("The Bear", 2022, tvdb: "403294") };
            foreach (var show in shows)
            {
                Starred(Alice, show);
            }

            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            foreach (var show in shows)
            {
                service.Heard(AddEpisode(show, 2, 1, "Premiere"));
            }

            await QuietAsync(service);
            var summary = Assert.Single(SentTo(Alice));
            Assert.Equal(LibraryNoticePlan.EpisodesTitle, summary.Title);
            Assert.Equal("Andor, Bluey, Severance and The Bear", summary.Body);

            // Past the hold the summary started (a summary counts as being told about each show in it), four shows at once
            // are four notices with the summary set above four.
            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.On, SummaryAbove = 4 };
            _clock.Advance(TimeSpan.FromHours(Configuration.ShowHoldHours));
            foreach (var show in shows)
            {
                service.Heard(AddEpisode(show, 2, 2, "Second"));
            }

            await QuietAsync(service);
            Assert.Equal(5, SentTo(Alice).Count);
        }

        /// <summary>
        /// More than 150 new things in one quiet period (a new library, a record lost) and nobody is told anything, the
        /// log says why, and they are known after; exactly 150 are told about.
        /// </summary>
        [Fact]
        public async Task TheFloodGuardHolds()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            for (var number = 1; number <= 151; number++)
            {
                service.Heard(AddEpisode(Bluey, 2, number, "Flood " + number));
            }

            await QuietAsync(service);
            Assert.Empty(_sent);
            Assert.Contains(_lines, line => line.Contains("151 new things came in one quiet period", StringComparison.Ordinal));

            service.Heard(AddEpisode(Bluey, 2, 1, "Flood 1 again"));
            await QuietAsync(service);
            Assert.Empty(_sent);

            for (var number = 1; number <= 150; number++)
            {
                service.Heard(AddEpisode(Bluey, 3, number, "Told " + number));
            }

            await QuietAsync(service);
            Assert.StartsWith("150 new episodes: ", Assert.Single(SentTo(Alice)).Body, StringComparison.Ordinal);
        }

        /// <summary>A switch that is off keeps its kind away, and only its kind.</summary>
        /// <param name="off">The switch that is off.</param>
        /// <param name="missing">The title of the notice that must not come.</param>
        [Theory]
        [InlineData("Episodes", "Bluey")]
        [InlineData("Films", "New film")]
        [InlineData("Shows", "New TV show")]
        [InlineData("Books", "New audiobook")]
        public async Task ASwitchOffKeepsItsKindAway(string off, string missing)
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            var switches = AllOn;
            switch (off)
            {
                case "Episodes":
                    switches.Episodes = false;
                    break;
                case "Films":
                    switches.Films = false;
                    break;
                case "Shows":
                    switches.Shows = false;
                    break;
                default:
                    switches.Books = false;
                    break;
            }

            service.SetSwitches(Alice.Id, switches);
            service.Heard(AddEpisode(Bluey, 1, 4, "The Sign"));
            service.Heard(AddFilm("Heat", "949"));
            service.Heard(AddShow("Andor", 2022, tvdb: "393189"));
            service.Heard(AddBook("Dune Messiah", "B00B7NPRY8"));
            await QuietAsync(service);

            var titles = SentTo(Alice).Select(notice => notice.Title).ToList();
            Assert.Equal(3, titles.Count);
            Assert.DoesNotContain(missing, titles);
        }

        /// <summary>In log mode everything is weighed and each notice written in the log, and nothing is sent.</summary>
        [Fact]
        public async Task LogModeSendsNothing()
        {
            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.Log };
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, AllOn);

            var sign = AddEpisode(Bluey, 1, 4, "The Sign");
            service.Heard(sign);
            service.Heard(AddFilm("Heat", "949"));
            await QuietAsync(service);

            Assert.Empty(_sent);
            _push.Verify(x => x.SendItemNoticeAsync(It.IsAny<Guid>(), It.IsAny<ItemNotice>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Contains(_lines, line => line.Contains("Library notice for alice (log only, not sent): Bluey: Season 1, episode 4: The Sign", StringComparison.Ordinal));
            Assert.Contains(_lines, line => line.Contains("Library notice for alice (log only, not sent): New film: Heat", StringComparison.Ordinal));
        }

        /// <summary>
        /// With the mode Off nothing is heard, read or written; switched on later, the record is filled first, so what
        /// came while it was off is known, not news.
        /// </summary>
        [Fact]
        public async Task OffIsNothingAtAllAndWhatCameMeanwhileIsKnown()
        {
            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.Off };
            Played(Alice, BlueyEpisodes[0], 10);
            var service = Service();
            service.Heard(AddEpisode(Bluey, 1, 4, "While Off"));
            Assert.Equal(0, service.Waiting);
            Assert.False(service.IsOffered);
            await service.LookAsync(Token);
            await QuietAsync(service);

            Assert.Equal(0, service.Waiting);
            Assert.Empty(Directory.GetFiles(_folder));
            _libraryManager.Verify(x => x.GetItemIds(It.IsAny<InternalItemsQuery>()), Times.Never);

            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.On };
            Assert.True(service.IsOffered);
            _push.Setup(x => x.IsAvailable).Returns(false);
            Assert.False(service.IsOffered);
            _push.Setup(x => x.IsAvailable).Returns(true);
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });
            await service.LookAsync(Token);
            service.Heard(AddEpisode(Bluey, 1, 4, "While Off, re-scanned"));
            var sign = AddEpisode(Bluey, 1, 5, "The Sign");
            service.Heard(sign);
            await QuietAsync(service);

            Assert.Equal(sign.Id, Assert.Single(SentTo(Alice)).ItemId);
        }

        /// <summary>
        /// What came is weighed once nothing new has come for the quiet period: each arrival starts the wait again, so a
        /// season landing one file at a time is one notice.
        /// </summary>
        [Fact]
        public async Task WhatCameWaitsForTheQuietPeriod()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            _clock.Advance(TimeSpan.FromMinutes(29));
            await service.LookAsync(Token);
            Assert.Empty(_sent);

            service.Heard(AddEpisode(Bluey, 1, 5, "Five"));
            _clock.Advance(TimeSpan.FromMinutes(2));
            await service.LookAsync(Token);
            Assert.Empty(_sent);
            Assert.Equal(2, service.Waiting);

            _clock.Advance(TimeSpan.FromMinutes(29));
            await service.LookAsync(Token);
            Assert.Equal("2 new episodes: Four and Five", Assert.Single(SentTo(Alice)).Body);
        }

        /// <summary>A library that never goes quiet still has its news told: nothing waits longer than six hours.</summary>
        [Fact]
        public async Task NothingWaitsLongerThanTheLongestHold()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            var number = 4;
            var waited = TimeSpan.Zero;
            while (waited < LibraryNoticeService.LongestHold)
            {
                Assert.Empty(_sent);
                service.Heard(AddEpisode(Bluey, 1, number++, "Trickle"));
                _clock.Advance(TimeSpan.FromMinutes(20));
                waited += TimeSpan.FromMinutes(20);
                await service.LookAsync(Token);
            }

            Assert.Single(SentTo(Alice));
        }

        /// <summary>
        /// A season arriving a file at a time over an afternoon, each file its own quiet period: the first is told at once,
        /// the rest wait for the hold and come as one notice when it is over, opening the newest.
        /// </summary>
        [Fact]
        public async Task ATrickleIsTwoNoticesNotOnePerQuietPeriod()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            await QuietAsync(service);
            Assert.Equal("Season 1, episode 4: Four", Assert.Single(SentTo(Alice)).Body);
            var toldAt = _clock.GetUtcNow();

            service.Heard(AddEpisode(Bluey, 1, 5, "Five"));
            await QuietAsync(service);
            var six = AddEpisode(Bluey, 1, 6, "Six");
            service.Heard(six);
            await QuietAsync(service);
            Assert.Single(SentTo(Alice));
            Assert.Equal(1, service.HeldShows);

            _clock.Advance(toldAt.AddHours(12) - _clock.GetUtcNow() - TimeSpan.FromMinutes(1));
            await service.LookAsync(Token);
            Assert.Single(SentTo(Alice));

            _clock.Advance(TimeSpan.FromMinutes(1));
            await service.LookAsync(Token);
            Assert.Equal(2, SentTo(Alice).Count);
            var both = SentTo(Alice)[1];
            Assert.Equal(("Bluey", "2 new episodes: Five and Six", six.Id), (both.Title, both.Body, both.ItemId));
            Assert.Equal(0, service.HeldShows);
            Assert.Contains(_lines, line => line.Contains("the hold on Bluey is over: 2 episode(s) that waited are told about now", StringComparison.Ordinal));
        }

        /// <summary>
        /// Somebody who asked for every episode on its own hears each as it is weighed: two at once as two, one inside the
        /// hold at once, four shows at once as four notices and never a summary. Beside them, somebody who has them
        /// together is held as before.
        /// </summary>
        [Fact]
        public async Task EveryEpisodeOnItsOwnIsNeverHeldOrSummed()
        {
            var shows = new[] { Bluey, AddShow("Andor", 2022, tvdb: "393189"), AddShow("Severance", 2022, tvdb: "371980"), AddShow("The Bear", 2022, tvdb: "403294") };
            foreach (var show in shows)
            {
                Starred(Alice, show);
                Starred(Bob, show);
            }

            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true, EachEpisode = true });
            service.SetSwitches(Bob.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            var four = AddEpisode(Bluey, 1, 4, "Four");
            var five = AddEpisode(Bluey, 1, 5, "Five");
            service.Heard(four);
            service.Heard(five);
            await QuietAsync(service);
            Assert.Equal(new[] { ("Season 1, episode 4: Four", four.Id), ("Season 1, episode 5: Five", five.Id) }, SentTo(Alice).Select(notice => (notice.Body, notice.ItemId)));
            Assert.Equal("2 new episodes: Four and Five", Assert.Single(SentTo(Bob)).Body);

            service.Heard(AddEpisode(Bluey, 1, 6, "Six"));
            await QuietAsync(service);
            Assert.Equal(3, SentTo(Alice).Count);
            Assert.Single(SentTo(Bob));

            foreach (var show in shows.Skip(1))
            {
                service.Heard(AddEpisode(show, 2, 1, "Premiere"));
            }

            service.Heard(AddEpisode(Bluey, 1, 7, "Seven"));
            await QuietAsync(service);
            Assert.Equal(7, SentTo(Alice).Count);
            Assert.DoesNotContain(SentTo(Alice), notice => notice.Title == LibraryNoticePlan.EpisodesTitle);

            // Bob: Bluey once, at the start; then the three other shows one by one (three is not above the summary's
            // three), and Bluey's seventh waits.
            Assert.Equal(new[] { "Andor", "Bluey", "Severance", "The Bear" }, SentTo(Bob).Select(notice => notice.Title).Order(StringComparer.Ordinal));
            Assert.Equal(1, service.HeldShows);
        }

        /// <summary>
        /// What waited is told as the library has it when the hold is over: an episode upgraded meanwhile (the new file is
        /// a new item, and is not news) is named and opened as the item there now; one deleted meanwhile, and one the
        /// person played meanwhile, are left out.
        /// </summary>
        [Fact]
        public async Task WhatWaitedIsToldAsTheLibraryHasItWhenTheHoldIsOver()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });
            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            await QuietAsync(service);

            var five = AddEpisode(Bluey, 1, 5, "Five");
            var six = AddEpisode(Bluey, 1, 6, "Six");
            var seven = AddEpisode(Bluey, 1, 7, "Seven");
            service.Heard(five);
            service.Heard(six);
            service.Heard(seven);
            await QuietAsync(service);
            Assert.Single(SentTo(Alice));

            _library.Remove(five);
            var betterFive = AddEpisode(Bluey, 1, 5, "Five");
            service.Heard(betterFive);
            await QuietAsync(service);
            Assert.Contains(_lines, line => line.Contains("weighed 1 item(s): 0 new to the library", StringComparison.Ordinal));
            _library.Remove(six);
            Played(Alice, seven, 0);

            _clock.Advance(TimeSpan.FromHours(12));
            await service.LookAsync(Token);
            Assert.Equal(2, SentTo(Alice).Count);
            var last = SentTo(Alice)[1];
            Assert.Equal(("Season 1, episode 5: Five", betterFive.Id), (last.Body, last.ItemId));
        }

        /// <summary>
        /// What is weighed in the same look as a show's hold ending is told with what waited, in one notice, what waited
        /// first, not as two notices about the one show at once.
        /// </summary>
        [Fact]
        public async Task WhatIsWeighedAsTheHoldEndsJoinsWhatWaited()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });
            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            await QuietAsync(service);
            var toldAt = _clock.GetUtcNow();
            service.Heard(AddEpisode(Bluey, 1, 5, "Five"));
            await QuietAsync(service);

            // No look between: the next one is past both the quiet period and the hold.
            _clock.Advance(toldAt.AddHours(12) - _clock.GetUtcNow() - TimeSpan.FromMinutes(10));
            service.Heard(AddEpisode(Bluey, 1, 6, "Six"));
            await QuietAsync(service);

            Assert.Equal(2, SentTo(Alice).Count);
            Assert.Equal("2 new episodes: Five and Six", SentTo(Alice)[1].Body);
        }

        /// <summary>With the hold set to 0, each quiet period's episodes are told at once, as before there was a hold.</summary>
        [Fact]
        public async Task NoHoldTellsEachQuietPeriodAtOnce()
        {
            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.On, ShowHoldHours = 0 };
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            await QuietAsync(service);
            service.Heard(AddEpisode(Bluey, 1, 5, "Five"));
            await QuietAsync(service);

            Assert.Equal(new[] { "Season 1, episode 4: Four", "Season 1, episode 5: Five" }, SentTo(Alice).Select(notice => notice.Body));
            Assert.Equal(0, service.HeldShows);
        }

        /// <summary>
        /// A show is held from when somebody had its episodes together. One whose new episode only somebody who asked for
        /// every episode heard about is not held, so the first person to start watching it hears of the next one at once.
        /// </summary>
        [Fact]
        public async Task OnlyHavingEpisodesTogetherStartsAHold()
        {
            Starred(Alice, Bluey);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true, EachEpisode = true });
            service.SetSwitches(Bob.Id, new LibraryPushSwitchesUpdate { Episodes = true });

            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            await QuietAsync(service);
            Assert.Single(SentTo(Alice));
            Assert.Empty(SentTo(Bob));

            Starred(Bob, Bluey);
            service.Heard(AddEpisode(Bluey, 1, 5, "Five"));
            await QuietAsync(service);
            Assert.Equal("Season 1, episode 5: Five", Assert.Single(SentTo(Bob)).Body);
        }

        /// <summary>Switched off, what is held is forgotten with everything else; switched on again, none of it is told.</summary>
        [Fact]
        public async Task OffForgetsWhatIsHeld()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Episodes = true });
            service.Heard(AddEpisode(Bluey, 1, 4, "Four"));
            await QuietAsync(service);
            service.Heard(AddEpisode(Bluey, 1, 5, "Five"));
            await QuietAsync(service);
            Assert.Equal(1, service.HeldShows);

            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.Off };
            await service.LookAsync(Token);
            Assert.Equal(0, service.HeldShows);

            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.On };
            _clock.Advance(TimeSpan.FromHours(13));
            await service.LookAsync(Token);
            Assert.Single(SentTo(Alice));
        }

        /// <summary>The switches carry the server's hold as the configuration has it now, for the app to say.</summary>
        [Fact]
        public async Task TheSwitchesCarryTheHold()
        {
            var service = await StartedAsync();
            Assert.Equal(12, service.SwitchesOf(Alice.Id).ShowHoldHours);

            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.On, ShowHoldHours = 6 };
            Assert.Equal(6, service.SwitchesOf(Alice.Id).ShowHoldHours);
        }

        /// <summary>
        /// Something whose details have not been fetched yet (ids come with them) waits a quiet period more, up to two;
        /// then it is weighed by what it has.
        /// </summary>
        [Fact]
        public async Task DetailsNotFetchedYetAreWaitedFor()
        {
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Films = true });

            var heat = AddFilm("Heat", "949");
            heat.DateLastRefreshed = DateTime.MinValue;
            service.Heard(heat);
            await QuietAsync(service);
            Assert.Empty(_sent);
            Assert.Equal(1, service.Waiting);

            heat.DateLastRefreshed = _clock.GetUtcNow().UtcDateTime;
            await QuietAsync(service);
            Assert.Equal("Heat", Assert.Single(SentTo(Alice)).Body);

            var alien = AddFilm("Alien", "348");
            alien.DateLastRefreshed = DateTime.MinValue;
            service.Heard(alien);
            await QuietAsync(service);
            await QuietAsync(service);
            Assert.Single(SentTo(Alice));
            await QuietAsync(service);
            Assert.Equal("Alien", SentTo(Alice)[^1].Body);
        }

        /// <summary>Nobody is told about what they cannot see, and an account switched off is told nothing.</summary>
        [Fact]
        public async Task NobodyIsToldWhatTheyCannotSee()
        {
            var service = await StartedAsync();
            foreach (var user in _users)
            {
                service.SetSwitches(user.Id, AllOn);
            }

            Carol.SetPermission(PermissionKind.IsDisabled, true);
            var heat = AddFilm("Heat", "949");
            _hidden.Add((Alice.Id, heat.Id));
            service.Heard(heat);
            await QuietAsync(service);

            Assert.Empty(SentTo(Alice));
            Assert.Equal("Heat", Assert.Single(SentTo(Bob)).Body);
            Assert.Empty(SentTo(Carol));
        }

        /// <summary>
        /// Nothing is weighed before the record is filled: a library that cannot be read at the first look leaves what
        /// came waiting, unweighed. Once the record is filled, what came before it is in it, so it is not news (as after
        /// a restart); what comes after is.
        /// </summary>
        [Fact]
        public async Task NothingIsWeighedBeforeTheRecordIsFilled()
        {
            Played(Alice, BlueyEpisodes[0], 10);
            var service = Service();
            service.SetSwitches(Alice.Id, AllOn);
            service.Heard(AddEpisode(Bluey, 1, 2, "Episode 2 (upgraded)"));
            service.Heard(AddEpisode(Bluey, 1, 4, "Came before the record"));
            _clock.Advance(TimeSpan.FromMinutes(31));
            _failingReads = 1;

            await Assert.ThrowsAsync<IOException>(() => service.LookAsync(Token));
            Assert.Empty(_sent);
            Assert.Equal(2, service.Waiting);

            await service.LookAsync(Token);
            Assert.Empty(_sent);
            Assert.Contains(_lines, line => line.Contains("weighed 2 item(s): 0 new to the library", StringComparison.Ordinal));

            var sign = AddEpisode(Bluey, 1, 5, "The Sign");
            service.Heard(sign);
            await QuietAsync(service);
            var notice = Assert.Single(SentTo(Alice));
            Assert.Equal(("Season 1, episode 5: The Sign", sign.Id), (notice.Body, notice.ItemId));
        }

        /// <summary>
        /// Audio description: everyone with that switch on who can see any of the items is told, about what they can see
        /// (a tap opens the newest of that); nobody else.
        /// </summary>
        [Fact]
        public async Task AudioDescriptionReachesOnlyThoseWhoAskedAndCanSeeIt()
        {
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Described = true });
            service.SetSwitches(Bob.Id, new LibraryPushSwitchesUpdate { Films = true, Episodes = true, Shows = true, Books = true });
            service.SetSwitches(Carol.Id, new LibraryPushSwitchesUpdate { Described = true });
            var older = BlueyEpisodes[0];
            var newer = BlueyEpisodes[1];
            older.PremiereDate = _start.AddDays(-300);
            newer.PremiereDate = _start.AddDays(-200);
            _hidden.Add((Carol.Id, newer.Id));

            var result = await service.AnnounceDescribedAsync(new[] { older.Id, newer.Id }, Array.Empty<string>(), "Bluey: audio description added to 2 episodes.", Token);

            Assert.NotNull(result);
            Assert.Equal((2, 2, false), (result.Told, result.Sent, result.LoggedOnly));
            var alices = Assert.Single(SentTo(Alice));
            Assert.Equal((LibraryNoticePlan.DescribedTitle, "Bluey: audio description added to 2 episodes.", newer.Id), (alices.Title, alices.Body, alices.ItemId));
            Assert.Equal(older.Id, Assert.Single(SentTo(Carol)).ItemId);
            Assert.Empty(SentTo(Bob));
        }

        /// <summary>
        /// The describing service names its files by path, which is all it knows of them: each is found in the library by
        /// its path, alone or beside ids (the same item named both ways is one), and paths count toward the 500 with
        /// ids; a path the library does not have finds nothing, and the log says which.
        /// </summary>
        [Fact]
        public async Task AudioDescriptionCanNameItsFilesByPath()
        {
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Described = true });
            Dune.Path = "/media/movies/Dune (2021)/Dune (2021).mkv";

            var byPath = await service.AnnounceDescribedAsync(Array.Empty<Guid>(), new[] { Dune.Path }, "Dune: audio description added.", Token);
            Assert.NotNull(byPath);
            Assert.Equal(1, byPath.Told);
            Assert.Equal(Dune.Id, Assert.Single(SentTo(Alice)).ItemId);

            var both = await service.AnnounceDescribedAsync(new[] { Dune.Id }, new[] { Dune.Path }, "Dune: audio description added.", Token);
            Assert.NotNull(both);
            Assert.Equal((1, 1), (both.Told, both.Sent));
            Assert.Equal(2, _lines.Count(line => line.StartsWith("Audio description notice for 1 item(s)", StringComparison.Ordinal)));

            Assert.Null(await service.AnnounceDescribedAsync(Array.Empty<Guid>(), new[] { "/tv/Bluey/Season 01/Bluey S01E01.mkv" }, "Bluey: described.", Token));
            Assert.Contains(_lines, line => line.Contains("1 of the 1 path(s) named are not in the library, such as /tv/Bluey/Season 01/Bluey S01E01.mkv", StringComparison.Ordinal));

            // 499 ids and two paths are 501: each path counts, not the paths together as one.
            var ids = Enumerable.Range(0, LibraryNoticeService.MostDescribedItems - 1).Select(_ => Guid.NewGuid()).ToList();
            await Assert.ThrowsAsync<ArgumentException>(() => service.AnnounceDescribedAsync(ids, new[] { Dune.Path, "/media/movies/Heat (1995)/Heat.mkv" }, "Too many.", Token));
            Assert.Equal(2, SentTo(Alice).Count);
        }

        /// <summary>In log mode an audio description notice is written in the log, counted, and not sent.</summary>
        [Fact]
        public async Task AudioDescriptionInLogModeIsOnlyLogged()
        {
            Configuration = new LibraryNoticeConfiguration { Mode = LibraryNoticeMode.Log };
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Described = true });

            var result = await service.AnnounceDescribedAsync(new[] { Dune.Id }, Array.Empty<string>(), "Dune: audio description added.", Token);

            Assert.NotNull(result);
            Assert.Equal((1, 0, true), (result.Told, result.Sent, result.LoggedOnly));
            Assert.Empty(_sent);
            Assert.Contains(_lines, line => line.Contains("Library notice for alice (log only, not sent): Audio description added: Dune: audio description added.", StringComparison.Ordinal));
        }

        /// <summary>A report naming nothing in the library is answered null; one with no sentence or too many items is refused.</summary>
        [Fact]
        public async Task AnAudioDescriptionReportMustNameSomethingAndSaySomething()
        {
            var service = await StartedAsync();
            service.SetSwitches(Alice.Id, new LibraryPushSwitchesUpdate { Described = true });

            Assert.Null(await service.AnnounceDescribedAsync(new[] { Guid.NewGuid() }, Array.Empty<string>(), "Gone: audio description added.", Token));
            await Assert.ThrowsAsync<ArgumentException>(() => service.AnnounceDescribedAsync(new[] { Dune.Id }, Array.Empty<string>(), "  ", Token));
            await Assert.ThrowsAsync<ArgumentException>(() => service.AnnounceDescribedAsync(Array.Empty<Guid>(), Array.Empty<string>(), "Nothing.", Token));
            var tooMany = Enumerable.Range(0, LibraryNoticeService.MostDescribedItems + 1).Select(_ => Guid.NewGuid()).ToList();
            await Assert.ThrowsAsync<ArgumentException>(() => service.AnnounceDescribedAsync(tooMany, Array.Empty<string>(), "Too many.", Token));
            Assert.Empty(_sent);
        }

        /// <summary>Told, not polled: what the library makes is heard through its own event while started, and not after stopping.</summary>
        [Fact]
        public async Task TheLibrarysEventIsHeardWhileStarted()
        {
            var service = Service();
            await service.StartAsync(Token);

            _libraryManager.Raise(x => x.ItemAdded += null, _libraryManager.Object, new ItemChangeEventArgs { Item = AddEpisode(Bluey, 1, 4, "Four"), Parent = Bluey });
            _libraryManager.Raise(x => x.ItemAdded += null, _libraryManager.Object, new ItemChangeEventArgs { Item = new MediaBrowser.Controller.Entities.Audio.Audio { Id = Guid.NewGuid() }, Parent = Bluey });
            Assert.Equal(1, service.Waiting);

            await service.StopAsync(Token);
            _libraryManager.Raise(x => x.ItemAdded += null, _libraryManager.Object, new ItemChangeEventArgs { Item = AddEpisode(Bluey, 1, 5, "Five"), Parent = Bluey });
            Assert.Equal(1, service.Waiting);
        }

        /// <summary>Only episodes, films, shows and first parts of books are weighed; nothing virtual, extra or owned.</summary>
        [Fact]
        public void OnlyWhatCanBeNewsIsWeighed()
        {
            Assert.True(LibraryNoticeService.IsWeighed(new Episode()));
            Assert.True(LibraryNoticeService.IsWeighed(new Movie()));
            Assert.True(LibraryNoticeService.IsWeighed(new Series()));
            Assert.True(LibraryNoticeService.IsWeighed(new AudioBook()));
            Assert.False(LibraryNoticeService.IsWeighed(new Episode { IsVirtualItem = true }));
            Assert.False(LibraryNoticeService.IsWeighed(new Movie { ExtraType = ExtraType.Trailer }));
            Assert.False(LibraryNoticeService.IsWeighed(new AudioBook { OwnerId = Guid.NewGuid() }));
            Assert.False(LibraryNoticeService.IsWeighed(new MediaBrowser.Controller.Entities.Audio.Audio()));
            Assert.False(LibraryNoticeService.IsWeighed(null));
        }

        /// <summary>A logger that keeps each line as it would be written.</summary>
        private sealed class LinesLogger : ILogger
        {
            private readonly ConcurrentQueue<string> _lines;

            public LinesLogger(ConcurrentQueue<string> lines)
            {
                _lines = lines;
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                _lines.Enqueue(formatter(state, exception));
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.LibraryNotices;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// Library notices: hears what the library gets, works out what is new to it and who asked to hear, and has it sent.
    /// </summary>
    /// <remarks>
    /// Told, not polled: each item the library makes is noted as it lands (<see cref="ILibraryManager.ItemAdded"/>), and
    /// once nothing new has come for the quiet period (or after <see cref="LongestHold"/> at the most), what came is
    /// weighed in one go. New means new to the library, never merely a new item: every thing is checked against the
    /// record of what the library has had (<see cref="LibraryKnownStore"/>), which is filled from the whole library,
    /// silently, whenever the notices are switched on and at every start after that, before anything is weighed. So
    /// an upgrade, a re-scan or a rebuilt library is not news, and what was waiting to be weighed when the server
    /// stopped is not told about either (it is in the library at the next start, so it is known).
    /// What each person has played and starred comes from <see cref="IUserDataManager"/>, in the server, not from
    /// one request per person. Sending goes through the podcast notices' devices and sender (<see cref="IPodcastPush"/>).
    /// With the mode Off nothing is watched, read, written or sent.
    /// A show's new episodes come together, one notice per show per quiet period; after one, the show's next episodes
    /// wait for the hold (<see cref="LibraryNoticeConfiguration.ShowHoldHours"/>) and are told together when it is
    /// over, so a season arriving a file at a time over an afternoon (a slow grab, a backfill) is two notices rather
    /// than one per quiet period it spans. Somebody who asked for every episode on its own hears each as it is weighed and is never held. What is
    /// held is kept in memory, like what is waiting to be weighed: a restart loses it, which costs a notice about
    /// episodes the person already heard the show was getting, and never sends anything twice.
    /// </remarks>
    public sealed class LibraryNoticeService : ILibraryNotices, IHostedService, IDisposable
    {
        /// <summary>
        /// How many more quiet periods an item whose details have not been fetched yet waits for them; after that it is
        /// weighed by what it has.
        /// </summary>
        public const int MostWaits = 2;

        /// <summary>
        /// The most items one audio description notice names.
        /// </summary>
        public const int MostDescribedItems = 500;

        /// <summary>
        /// How many items are read from the library at once.
        /// </summary>
        private const int ReadAtOnce = 500;

        /// <summary>
        /// The longest what came is held before it is weighed, however much keeps coming: a library that never goes
        /// quiet still has its news told the same day.
        /// </summary>
        public static readonly TimeSpan LongestHold = TimeSpan.FromHours(6);

        /// <summary>
        /// How often the service looks whether the quiet period is over.
        /// </summary>
        public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(20);

        /// <summary>
        /// How long after the server starts the service first looks: the record is filled then, out of the starting's way.
        /// </summary>
        public static readonly TimeSpan FirstLookAfter = TimeSpan.FromMinutes(2);

        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly IServerConfigurationManager _configurationManager;
        private readonly IPodcastPush _push;
        private readonly ILogger _logger;
        private readonly TimeProvider _time;
        private readonly LibraryKnownStore _known;
        private readonly LibraryPushStore _switches;
        private readonly object _waitingLock = new();
        private readonly Dictionary<Guid, int> _waiting = new();
        private readonly SemaphoreSlim _weighing = new(1, 1);

        // When those who have a show's episodes together were last told about its new ones, and the episodes waiting for
        // a show's hold to end. Read and changed only inside a look, which holds _weighing.
        private readonly Dictionary<Guid, DateTime> _showToldAt = new();
        private readonly Dictionary<Guid, (Series Show, List<NewEpisode> Episodes)> _held = new();
        private DateTime? _firstWaitingAt;
        private DateTime _lastWaitingAt;
        private bool _recordFilled;
        private bool _saidConfigurationMissing;
        private ITimer? _looker;

        /// <summary>
        /// Initializes a new instance of the <see cref="LibraryNoticeService"/> class.
        /// </summary>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="userManager">The user manager.</param>
        /// <param name="userDataManager">The user data manager, for what people played and starred.</param>
        /// <param name="configurationManager">The configuration manager, for the mode and the numbers, and where the files are kept.</param>
        /// <param name="push">The podcast notices' devices and sender.</param>
        /// <param name="logger">The logger.</param>
        public LibraryNoticeService(
            ILibraryManager libraryManager,
            IUserManager userManager,
            IUserDataManager userDataManager,
            IServerConfigurationManager configurationManager,
            IPodcastPush push,
            ILogger<LibraryNoticeService> logger)
            : this(
                libraryManager,
                userManager,
                userDataManager,
                configurationManager,
                push,
                logger,
                Path.Combine(configurationManager?.ApplicationPaths.DataPath ?? throw new ArgumentNullException(nameof(configurationManager)), LibraryKnownStore.FileName),
                Path.Combine(configurationManager.ApplicationPaths.ConfigurationDirectoryPath, LibraryPushStore.FileName),
                TimeProvider.System)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="LibraryNoticeService"/> class, with its files and clock given, for tests.
        /// </summary>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="userManager">The user manager.</param>
        /// <param name="userDataManager">The user data manager.</param>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <param name="push">The devices and sender.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="knownPath">The record of what the library has had.</param>
        /// <param name="switchesPath">The users' switches.</param>
        /// <param name="time">The clock.</param>
        internal LibraryNoticeService(
            ILibraryManager libraryManager,
            IUserManager userManager,
            IUserDataManager userDataManager,
            IServerConfigurationManager configurationManager,
            IPodcastPush push,
            ILogger logger,
            string knownPath,
            string switchesPath,
            TimeProvider time)
        {
            _libraryManager = libraryManager;
            _userManager = userManager;
            _userDataManager = userDataManager;
            _configurationManager = configurationManager;
            _push = push;
            _logger = logger;
            _time = time;
            _known = new LibraryKnownStore(knownPath, logger);
            _switches = new LibraryPushStore(switchesPath, logger);
        }

        /// <inheritdoc />
        public bool IsOffered => _push.IsAvailable && Configuration().Mode != LibraryNoticeMode.Off;

        /// <summary>
        /// Gets how many items are waiting to be weighed.
        /// </summary>
        internal int Waiting
        {
            get
            {
                lock (_waitingLock)
                {
                    return _waiting.Count;
                }
            }
        }

        /// <summary>
        /// Gets how many shows have episodes waiting for their hold to end.
        /// </summary>
        internal int HeldShows => _held.Count;

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        /// <inheritdoc />
        public LibraryPushSwitches SwitchesOf(Guid userId)
        {
            var switches = _switches.SwitchesOf(userId);
            switches.ShowHoldHours = Configuration().ShowHoldHours;
            return switches;
        }

        /// <inheritdoc />
        public void SetSwitches(Guid userId, LibraryPushSwitchesUpdate change)
        {
            ArgumentNullException.ThrowIfNull(change);

            _switches.Change(userId, change, Now);
            var now = _switches.SwitchesOf(userId);
            _logger.LogInformation(
                "Library notice switches of user {User}: episodes {Episodes} (each on its own {EachEpisode}), films {Films}, shows {Shows}, books {Books}, described {Described}",
                userId.ToString("N", CultureInfo.InvariantCulture),
                now.Episodes,
                now.EachEpisode,
                now.Films,
                now.Shows,
                now.Books,
                now.Described);
        }

        /// <inheritdoc />
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _libraryManager.ItemAdded += OnItemAdded;
            _looker = _time.CreateTimer(_ => _ = LookSafelyAsync(), null, FirstLookAfter, LookEvery);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task StopAsync(CancellationToken cancellationToken)
        {
            _libraryManager.ItemAdded -= OnItemAdded;
            _looker?.Dispose();
            _looker = null;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _libraryManager.ItemAdded -= OnItemAdded;
            _looker?.Dispose();
            _weighing.Dispose();
        }

        /// <inheritdoc />
        public async Task<LibraryNoticeResult?> AnnounceDescribedAsync(IReadOnlyList<Guid> itemIds, IReadOnlyList<string> paths, string summary, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(itemIds);
            ArgumentNullException.ThrowIfNull(paths);

            var sentence = (summary ?? string.Empty).Trim();
            if (sentence.Length == 0 || new StringInfo(sentence).LengthInTextElements > PodcastPushPlan.LongestNoticeBody)
            {
                throw new ArgumentException("The summary must be a sentence of at most " + PodcastPushPlan.LongestNoticeBody.ToString(CultureInfo.InvariantCulture) + " characters.", nameof(summary));
            }

            var ids = itemIds.Where(id => !id.Equals(Guid.Empty)).Distinct().ToList();
            var files = paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path.Trim()).Distinct(StringComparer.Ordinal).ToList();
            var named = ids.Count + files.Count;
            if (named == 0 || named > MostDescribedItems)
            {
                throw new ArgumentException("Name from 1 to " + MostDescribedItems.ToString(CultureInfo.InvariantCulture) + " items, by id or by the path of their file.", nameof(itemIds));
            }

            var items = ids.Chunk(ReadAtOnce).SelectMany(chunk => _libraryManager.GetItemList(new InternalItemsQuery { ItemIds = chunk })).ToList();

            // The describing service knows its files by path, never by the library's ids; the library finds each by it.
            var notFound = new List<string>();
            foreach (var path in files)
            {
                if (_libraryManager.FindByPath(path, false) is not { } found)
                {
                    notFound.Add(path);
                    continue;
                }

                if (!items.Any(item => item.Id.Equals(found.Id)))
                {
                    items.Add(found);
                }
            }

            if (notFound.Count > 0)
            {
                // Said with one of them: a path the server sees differently from the describing service is the usual cause.
                _logger.LogInformation(
                    "Audio description notice: {Missing} of the {Named} path(s) named are not in the library, such as {Path}",
                    notFound.Count,
                    files.Count,
                    notFound[0]);
            }

            if (items.Count == 0)
            {
                return null;
            }

            var configuration = Configuration();
            var result = new LibraryNoticeResult { LoggedOnly = configuration.Mode == LibraryNoticeMode.Log };
            if (configuration.Mode == LibraryNoticeMode.Off)
            {
                return result;
            }

            var arrivals = items.Select(Arrival).ToList();
            foreach (var entry in _switches.Everyone().Where(entry => entry.Described))
            {
                var user = Listener(entry.UserId);
                if (user is null)
                {
                    continue;
                }

                // Told about what they can see of it; somebody who can see none of it is not told at all.
                var visible = arrivals.Where(arrival => CanSee(user, arrival.ItemId)).ToList();
                if (visible.Count == 0)
                {
                    continue;
                }

                result.Told++;
                var notice = LibraryNoticePlan.DescribedNotice(sentence, visible);
                var sent = await DeliverAsync(user, notice, configuration.Mode, cancellationToken).ConfigureAwait(false);
                result.Sent += sent.Sent;
                result.Failed += sent.Failed;
                result.Dropped += sent.Dropped;
            }

            _logger.LogInformation(
                "Audio description notice for {Items} item(s): {Told} user(s) told{Mode}, sent {Sent}, failed {Failed}, dropped {Dropped}",
                items.Count,
                result.Told,
                result.LoggedOnly ? " (log only, nothing sent)" : string.Empty,
                result.Sent,
                result.Failed,
                result.Dropped);
            return result;
        }

        /// <summary>
        /// Whether an item the library made is something library notices weigh: an episode, a film, a show, or a book
        /// (its first part; the parts after it are the book's own items, never news), and nothing virtual or extra.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <returns>True when it is weighed.</returns>
        internal static bool IsWeighed(BaseItem? item)
        {
            return item is Episode or Movie or Series or AudioBook
                && !item.IsVirtualItem
                && item.ExtraType is null
                && item.OwnerId.Equals(Guid.Empty);
        }

        /// <summary>
        /// Notes an item for the next weighing, as the library's event does.
        /// </summary>
        /// <param name="item">The item the library made.</param>
        internal void Heard(BaseItem item)
        {
            if (!IsWeighed(item) || Configuration().Mode == LibraryNoticeMode.Off)
            {
                return;
            }

            Wait(item.Id, 0);
        }

        /// <summary>
        /// Looks once: with the mode Off, forgets what was waiting; otherwise fills the record of what the library has
        /// had if it is not filled yet, and weighs what came once the quiet period is over.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task that completes when the look is done.</returns>
        internal async Task LookAsync(CancellationToken cancellationToken)
        {
            // One look at a time; one that finds another still weighing leaves it be.
            if (!await _weighing.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            try
            {
                var configuration = Configuration();
                if (configuration.Mode == LibraryNoticeMode.Off)
                {
                    lock (_waitingLock)
                    {
                        _waiting.Clear();
                        _firstWaitingAt = null;
                    }

                    _held.Clear();
                    _showToldAt.Clear();

                    // Switched on again later, the record is filled again first: what came while off is known then.
                    _recordFilled = false;
                    return;
                }

                if (!_recordFilled)
                {
                    FillRecord();
                    _recordFilled = true;
                }

                var batch = TakeWhatCame(configuration);
                if (batch is not null)
                {
                    await WeighAsync(batch, configuration, cancellationToken).ConfigureAwait(false);
                }
                else if (_held.Count > 0)
                {
                    // Nothing new: only what waited for a hold that is over, if any has ended.
                    await TellAsync(new LibraryNews(), configuration, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _weighing.Release();
            }
        }

        /// <summary>
        /// Adds everything the library holds to the record of what it has had, telling nobody: what is here now is
        /// never news.
        /// </summary>
        internal void FillRecord()
        {
            var clock = Stopwatch.StartNew();
            var read = _known.Load();
            var added = 0;

            // Shows first, so that every episode can be put under each name its show goes by.
            var showNames = new Dictionary<Guid, IReadOnlyList<string>>();
            foreach (var series in Everything<Series>(BaseItemKind.Series))
            {
                var names = LibraryNoticeKeys.ShowNames(series);
                showNames[series.Id] = names;
                added += _known.Note(LibraryNoticeKeys.ShowKeys(names));
            }

            foreach (var episode in Everything<Episode>(BaseItemKind.Episode))
            {
                if (showNames.TryGetValue(episode.SeriesId, out var names))
                {
                    added += _known.Note(EpisodeKeys(names, episode));
                }
            }

            foreach (var movie in Everything<Movie>(BaseItemKind.Movie))
            {
                added += _known.Note(LibraryNoticeKeys.FilmKeys(movie));
            }

            foreach (var book in Everything<AudioBook>(BaseItemKind.AudioBook))
            {
                added += _known.Note(LibraryNoticeKeys.BookKeys(book));
            }

            _known.Save();
            _logger.LogInformation(
                "Library notices: the record of what the library has had holds {Count} lines ({Read} read, {Added} added from the library as it is now, nobody told); took {Seconds:0.0} s",
                _known.Count,
                read,
                added,
                clock.Elapsed.TotalSeconds);
        }

        /// <summary>
        /// Weighs what came: what is new to the library, noted as known whatever it is, then each person told what they
        /// asked for, can see, and (for episodes) are watching and have not played.
        /// </summary>
        /// <param name="batch">What came: each item, and how many quiet periods it has waited for its details already.</param>
        /// <param name="configuration">The mode and the numbers.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task that completes when everyone has been told.</returns>
        internal async Task WeighAsync(IReadOnlyDictionary<Guid, int> batch, LibraryNoticeConfiguration configuration, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(batch);
            ArgumentNullException.ThrowIfNull(configuration);

            var news = new LibraryNews();
            var shows = new Dictionary<Guid, Series?>();
            int known = 0, waiting = 0, untold = 0, gone = 0;
            foreach (var chunk in batch.Keys.Chunk(ReadAtOnce))
            {
                var items = _libraryManager.GetItemList(new InternalItemsQuery { ItemIds = chunk }).Where(IsWeighed).ToList();
                gone += chunk.Length - items.Count;
                foreach (var item in items.OrderBy(item => item.DateCreated))
                {
                    var show = item is Episode episode ? ShowOf(episode, shows) : null;

                    // Details not fetched yet: a show's ids, a film's ids and a book's tags come with them. Weighed
                    // later, up to MostWaits quiet periods; then by what it has.
                    var waits = batch[item.Id];
                    if (waits < MostWaits && (NotFetchedYet(item) || NotFetchedYet(show)))
                    {
                        Wait(item.Id, waits + 1);
                        waiting++;
                        continue;
                    }

                    switch (Weigh(item, show, news))
                    {
                        case LibraryWeight.Known:
                            known++;
                            break;
                        case LibraryWeight.Untold:
                            untold++;
                            break;
                    }
                }
            }

            try
            {
                _known.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Kept in memory and written next time; nothing is lost while the server runs.
                _logger.LogWarning(ex, "Library notices: the record of what the library has had could not be written; it is tried again next time");
            }

            _logger.LogInformation(
                "Library notices: weighed {Items} item(s): {New} new to the library ({Episodes} episode(s) of {Shows} show(s), {Films} film(s), {NewShows} TV show(s), {Books} audiobook(s)), {Known} known already, {Waiting} waiting for their details, {Untold} with nothing to know them by again, {Gone} gone",
                batch.Count,
                news.Total,
                news.EpisodeCount,
                news.Episodes.Count,
                news.Films.Count,
                news.Shows.Count,
                news.Books.Count,
                known,
                waiting,
                untold,
                gone);

            if (news.Total == 0)
            {
                return;
            }

            if (LibraryNoticePlan.IsFlood(news.Total, configuration.FloodAbove))
            {
                _logger.LogWarning(
                    "Library notices: {Count} new things came in one quiet period, more than the {Most} that are told about (the flood guard); nobody is told about them, and they are known now",
                    news.Total,
                    configuration.FloodAbove);
                return;
            }

            await TellAsync(news, configuration, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether an item has never had its details fetched (the refresh that follows its making stamps the time).
        /// </summary>
        private static bool NotFetchedYet(BaseItem? item) => item is not null && item.DateLastRefreshed == DateTime.MinValue;

        private static IEnumerable<string> EpisodeKeys(IReadOnlyList<string> showNames, Episode episode)
        {
            var season = episode.ParentIndexNumber ?? 0;
            return LibraryNoticeKeys.EpisodeNumbers(episode).SelectMany(number => LibraryNoticeKeys.EpisodeKeys(showNames, season, number));
        }

        private static LibraryArrival Arrival(BaseItem item)
        {
            return new LibraryArrival(item.Id, item.Name ?? string.Empty, item.PremiereDate, item.DateCreated, item.ParentIndexNumber, item.IndexNumber);
        }

        private void OnItemAdded(object? sender, ItemChangeEventArgs e)
        {
            try
            {
                Heard(e.Item);
            }
            catch (Exception ex)
            {
                // The library's own work goes on whatever happens here.
                _logger.LogError(ex, "Library notices: a new item could not be noted");
            }
        }

        private async Task LookSafelyAsync()
        {
            try
            {
                await LookAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // What was waiting and could not be weighed is tried again at the next look.
                _logger.LogError(ex, "Library notices: a look at what came failed; it is tried again shortly");
            }
        }

        private void Wait(Guid itemId, int waits)
        {
            lock (_waitingLock)
            {
                var now = Now;
                _waiting[itemId] = _waiting.TryGetValue(itemId, out var had) ? Math.Max(had, waits) : waits;
                _firstWaitingAt ??= now;
                _lastWaitingAt = now;
            }
        }

        /// <summary>
        /// What came, once nothing new has come for the quiet period or it has waited <see cref="LongestHold"/>; null before then.
        /// </summary>
        private Dictionary<Guid, int>? TakeWhatCame(LibraryNoticeConfiguration configuration)
        {
            lock (_waitingLock)
            {
                if (_waiting.Count == 0)
                {
                    return null;
                }

                var now = Now;
                var quiet = now - _lastWaitingAt >= TimeSpan.FromMinutes(configuration.QuietMinutes);
                var heldLongest = _firstWaitingAt is { } first && now - first >= LongestHold;
                if (!quiet && !heldLongest)
                {
                    return null;
                }

                var batch = new Dictionary<Guid, int>(_waiting);
                _waiting.Clear();
                _firstWaitingAt = null;
                return batch;
            }
        }

        private Series? ShowOf(Episode episode, Dictionary<Guid, Series?> shows)
        {
            if (!shows.TryGetValue(episode.SeriesId, out var show))
            {
                show = episode.SeriesId.Equals(Guid.Empty) ? null : _libraryManager.GetItemById(episode.SeriesId) as Series;
                shows[episode.SeriesId] = show;
            }

            return show;
        }

        /// <summary>
        /// Weighs one item: new or known, noted as known either way.
        /// </summary>
        private LibraryWeight Weigh(BaseItem item, Series? show, LibraryNews news)
        {
            switch (item)
            {
                case Episode episode:
                {
                    var numbers = LibraryNoticeKeys.EpisodeNumbers(episode);
                    if (show is null || numbers.Count == 0)
                    {
                        // A special with no number, or an episode with no show, is nothing that can be known again.
                        return LibraryWeight.Untold;
                    }

                    var names = LibraryNoticeKeys.ShowNames(show);
                    var season = episode.ParentIndexNumber ?? 0;
                    var newNumbers = numbers.Where(number => !_known.AnyKnown(LibraryNoticeKeys.EpisodeKeys(names, season, number))).ToList();
                    _known.Note(EpisodeKeys(names, episode));
                    if (newNumbers.Count == 0)
                    {
                        return LibraryWeight.Known;
                    }

                    // Named by its first new number: a file holding episodes 5 and 6, of which only 6 is new, is told as 6.
                    news.Add(show, episode, new LibraryArrival(episode.Id, episode.Name ?? string.Empty, episode.PremiereDate, episode.DateCreated, season, newNumbers[0], newNumbers.Count));
                    return LibraryWeight.New;
                }

                case Series series:
                    return Noted(LibraryNoticeKeys.ShowKeys(LibraryNoticeKeys.ShowNames(series)), series, news.Shows);

                case Movie movie:
                    return Noted(LibraryNoticeKeys.FilmKeys(movie), movie, news.Films);

                case AudioBook book:
                    return Noted(LibraryNoticeKeys.BookKeys(book), book, news.Books);

                default:
                    return LibraryWeight.Untold;
            }
        }

        private LibraryWeight Noted(IReadOnlyList<string> keys, BaseItem item, List<LibraryArrival> news)
        {
            if (keys.Count == 0)
            {
                // Without an id it could come back as something new after any rebuild, so it is never told about.
                _logger.LogInformation("Library notices: {Name} ({Item}) has nothing to know it by again (a film needs a TMDB or IMDb id, a book an ASIN or ISBN), so it is not told about", item.Name, item.Id.ToString("N", CultureInfo.InvariantCulture));
                return LibraryWeight.Untold;
            }

            var isNew = !_known.AnyKnown(keys);
            _known.Note(keys);
            if (!isNew)
            {
                return LibraryWeight.Known;
            }

            news.Add(Arrival(item));
            return LibraryWeight.New;
        }

        /// <summary>
        /// Tells each person what they asked for of what came, and what waited for a hold that is over: every episode on
        /// its own as it is weighed for those who chose that, and for everyone else a show's episodes together, held
        /// while the show was told about within the hold.
        /// </summary>
        private async Task TellAsync(LibraryNews news, LibraryNoticeConfiguration configuration, CancellationToken cancellationToken)
        {
            var now = Now;
            var hold = TimeSpan.FromHours(configuration.ShowHoldHours);
            if (news.Total == 0 && _held.Keys.All(showId => IsHeld(showId, hold, now)))
            {
                return;
            }

            IReadOnlyList<LibraryPushUser> everyone;
            try
            {
                _switches.Prune(UserExists);
                everyone = _switches.Everyone();
            }
            catch (PodcastPushUnavailableException)
            {
                // The store has said why, once; nobody is told until it can be read, and nothing held is let go meanwhile.
                return;
            }

            var together = TakeTogether(news, hold, now);
            var toldTogether = new HashSet<Guid>();
            int users = 0, notices = 0, sent = 0, failed = 0, dropped = 0;
            foreach (var entry in everyone)
            {
                var user = Listener(entry.UserId);
                if (user is null)
                {
                    continue;
                }

                IReadOnlyList<LibraryShowArrivals> shows = Array.Empty<LibraryShowArrivals>();
                if (entry.Episodes)
                {
                    // Every episode on its own: what came now, never held. Together: what came now of shows not held, with
                    // what waited for a hold that is over.
                    shows = EpisodesFor(user, entry.EachEpisode ? news.Episodes.Values : together.Values, configuration);
                }

                var films = entry.Films ? Visible(user, news.Films) : Array.Empty<LibraryArrival>();
                var newShows = entry.Shows ? Visible(user, news.Shows) : Array.Empty<LibraryArrival>();
                var books = entry.Books ? Visible(user, news.Books) : Array.Empty<LibraryArrival>();
                var theirs = LibraryNoticePlan.NoticesFor(shows, films, newShows, books, configuration.SummaryAbove, entry.EachEpisode);
                if (theirs.Count == 0)
                {
                    continue;
                }

                if (!entry.EachEpisode)
                {
                    toldTogether.UnionWith(shows.Select(show => show.ShowId));
                }

                users++;
                foreach (var notice in theirs)
                {
                    notices++;
                    var result = await DeliverAsync(user, notice, configuration.Mode, cancellationToken).ConfigureAwait(false);
                    sent += result.Sent;
                    failed += result.Failed;
                    dropped += result.Dropped;
                }
            }

            // A show is held from when somebody had its episodes together; one nobody was told about is not held at all.
            foreach (var showId in toldTogether)
            {
                _showToldAt[showId] = now;
            }

            foreach (var showId in _showToldAt.Keys.Where(showId => !IsHeld(showId, hold, now) && !_held.ContainsKey(showId)).ToList())
            {
                _showToldAt.Remove(showId);
            }

            _logger.LogInformation(
                "Library notices: {Notices} notice(s) for {Users} user(s){Mode}: sent {Sent}, failed {Failed}, dropped {Dropped}",
                notices,
                users,
                configuration.Mode == LibraryNoticeMode.Log ? " (log only, nothing sent)" : string.Empty,
                sent,
                failed,
                dropped);
        }

        /// <summary>
        /// The new episodes those who have them together hear about now, by show: what came of shows not held, and what
        /// waited for a hold that is over (that first). What came of a held show is added to what it holds.
        /// </summary>
        private Dictionary<Guid, (Series Show, List<NewEpisode> Episodes)> TakeTogether(LibraryNews news, TimeSpan hold, DateTime now)
        {
            var together = new Dictionary<Guid, (Series Show, List<NewEpisode> Episodes)>();
            foreach (var pair in news.Episodes)
            {
                var (show, episodes) = pair.Value;
                if (!IsHeld(pair.Key, hold, now))
                {
                    together[pair.Key] = (show, new List<NewEpisode>(episodes));
                    continue;
                }

                if (!_held.TryGetValue(pair.Key, out var waiting))
                {
                    waiting = (show, new List<NewEpisode>());
                    _held[pair.Key] = waiting;
                }

                waiting.Episodes.AddRange(episodes);
                var until = _showToldAt[pair.Key] + hold;
                _logger.LogInformation(
                    "Library notices: {Count} new episode(s) of {Show} wait for its hold, until {Until:u} ({Waiting} waiting in all), for those who have a show's episodes together",
                    episodes.Count,
                    show.Name,
                    until,
                    waiting.Episodes.Count);
            }

            foreach (var showId in _held.Keys.Where(showId => !IsHeld(showId, hold, now)).ToList())
            {
                var (show, waited) = _held[showId];
                _held.Remove(showId);
                var still = waited.Select(StillHere).OfType<NewEpisode>().ToList();
                _logger.LogInformation(
                    "Library notices: the hold on {Show} is over: {Count} episode(s) that waited are told about now ({Gone} gone meanwhile)",
                    show.Name,
                    still.Count,
                    waited.Count - still.Count);
                if (still.Count == 0)
                {
                    continue;
                }

                if (together.TryGetValue(showId, out var fresh))
                {
                    fresh.Episodes.InsertRange(0, still);
                }
                else
                {
                    together[showId] = (show, still);
                }
            }

            return together;
        }

        /// <summary>
        /// Whether a show's new episodes wait: somebody had its episodes together within the hold.
        /// </summary>
        private bool IsHeld(Guid showId, TimeSpan hold, DateTime now)
        {
            return hold > TimeSpan.Zero && _showToldAt.TryGetValue(showId, out var toldAt) && now - toldAt < hold;
        }

        /// <summary>
        /// A held episode as the library has it now: the same item, or, when that was replaced meanwhile (an upgraded
        /// file is a new item, and the new one is not news), the episode under the same show with the same season and
        /// number; null when it is gone.
        /// </summary>
        private NewEpisode? StillHere(NewEpisode waited)
        {
            if (_libraryManager.GetItemById(waited.Item.Id) is Episode same && !same.IsVirtualItem)
            {
                return waited with { Item = same };
            }

            if (waited.Arrival.Number is null || waited.Item.SeriesId.Equals(Guid.Empty))
            {
                return null;
            }

            var replacement = _libraryManager.GetItemList(new InternalItemsQuery
            {
                AncestorIds = new[] { waited.Item.SeriesId },
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                ParentIndexNumber = waited.Arrival.Season,
                IndexNumber = waited.Arrival.Number,
                Recursive = true,
                IsVirtualItem = false,
            }).OfType<Episode>().FirstOrDefault(episode => !episode.IsVirtualItem);
            if (replacement is null)
            {
                return null;
            }

            var arrival = waited.Arrival with { ItemId = replacement.Id, Name = replacement.Name ?? waited.Arrival.Name };
            return new NewEpisode(replacement, arrival);
        }

        /// <summary>
        /// The new episodes one user hears about: of shows they can see and are watching, the episodes they can see and
        /// have not played.
        /// </summary>
        private List<LibraryShowArrivals> EpisodesFor(User user, IEnumerable<(Series Show, List<NewEpisode> Episodes)> news, LibraryNoticeConfiguration configuration)
        {
            var told = new List<LibraryShowArrivals>();
            foreach (var (show, episodes) in news)
            {
                if (!CanSee(user, show.Id) || !IsWatching(user, show, configuration.WatchingDays))
                {
                    continue;
                }

                var visible = episodes.Where(episode => CanSee(user, episode.Item.Id)).ToList();
                if (visible.Count == 0)
                {
                    continue;
                }

                var played = _userDataManager.GetUserDataBatch(visible.Select(episode => (BaseItem)episode.Item).ToList(), user);
                var unplayed = visible
                    .Where(episode => !(played.TryGetValue(episode.Item.Id, out var data) && data.Played))
                    .Select(episode => episode.Arrival)
                    .ToList();
                if (unplayed.Count > 0)
                {
                    told.Add(new LibraryShowArrivals(show.Id, show.Name ?? string.Empty, unplayed));
                }
            }

            return told;
        }

        /// <summary>
        /// Whether a user is watching a show: they starred it, or played an episode of it within the watching window.
        /// </summary>
        private bool IsWatching(User user, Series show, int watchingDays)
        {
            var starred = _userDataManager.GetUserDataBatch(new BaseItem[] { show }, user);
            if (starred.TryGetValue(show.Id, out var showData) && showData.IsFavorite)
            {
                return true;
            }

            var since = Now - TimeSpan.FromDays(watchingDays);
            var episodes = _libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                AncestorIds = new[] { show.Id },
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true,
                IsVirtualItem = false,
            });
            var played = _userDataManager.GetUserDataBatch(episodes, user);
            return played.Values.Any(data => data.LastPlayedDate is { } at && at >= since);
        }

        private LibraryArrival[] Visible(User user, List<LibraryArrival> arrivals)
        {
            return arrivals.Where(arrival => CanSee(user, arrival.ItemId)).ToArray();
        }

        private bool CanSee(User user, Guid itemId) => _libraryManager.GetItemById<BaseItem>(itemId, user) is not null;

        /// <summary>
        /// The user, when they are still on the server and their account is not switched off.
        /// </summary>
        private User? Listener(Guid userId)
        {
            var user = userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId);
            return user is null || user.HasPermission(PermissionKind.IsDisabled) ? null : user;
        }

        private bool UserExists(Guid userId) => !userId.Equals(Guid.Empty) && _userManager.GetUserById(userId) is not null;

        private async Task<PushNoticeResult> DeliverAsync(User user, ItemNotice notice, LibraryNoticeMode mode, CancellationToken cancellationToken)
        {
            if (mode != LibraryNoticeMode.On)
            {
                _logger.LogInformation(
                    "Library notice for {User} (log only, not sent): {Title}: {Body} (opens {Item})",
                    user.Username,
                    notice.Title,
                    notice.Body,
                    notice.ItemId.ToString("N", CultureInfo.InvariantCulture));
                return new PushNoticeResult();
            }

            try
            {
                return await _push.SendItemNoticeAsync(user.Id, notice, cancellationToken).ConfigureAwait(false)
                    ?? new PushNoticeResult();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One person's failure never stops the next person being told.
                _logger.LogWarning(ex, "Library notices: a notice to user {User} could not be sent", user.Id.ToString("N", CultureInfo.InvariantCulture));
                return new PushNoticeResult { Failed = 1 };
            }
        }

        /// <summary>
        /// The configuration as it is now, kept in range; Off when it cannot be had.
        /// </summary>
        private LibraryNoticeConfiguration Configuration()
        {
            try
            {
                return _configurationManager.GetConfiguration<LibraryNoticeConfiguration>(LibraryNoticeConfigurationStore.StoreKey).Bounded();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!_saidConfigurationMissing)
                {
                    _saidConfigurationMissing = true;
                    _logger.LogError(ex, "Library notices: their configuration could not be read, so they are off");
                }

                return new LibraryNoticeConfiguration();
            }
        }

        /// <summary>
        /// Every item of one kind in the library that library notices weigh, read a few hundred at a time.
        /// </summary>
        private IEnumerable<T> Everything<T>(BaseItemKind kind)
            where T : BaseItem
        {
            var ids = _libraryManager.GetItemIds(new InternalItemsQuery { IncludeItemTypes = new[] { kind }, Recursive = true, IsVirtualItem = false });
            foreach (var chunk in ids.Chunk(ReadAtOnce))
            {
                foreach (var item in _libraryManager.GetItemList(new InternalItemsQuery { ItemIds = chunk }).OfType<T>())
                {
                    if (IsWeighed(item))
                    {
                        yield return item;
                    }
                }
            }
        }

        /// <summary>
        /// What one quiet period brought that is new to the library.
        /// </summary>
        private sealed class LibraryNews
        {
            /// <summary>
            /// Gets the new episodes, by show.
            /// </summary>
            public Dictionary<Guid, (Series Show, List<NewEpisode> Episodes)> Episodes { get; } = new();

            /// <summary>
            /// Gets the new films.
            /// </summary>
            public List<LibraryArrival> Films { get; } = new();

            /// <summary>
            /// Gets the new TV shows.
            /// </summary>
            public List<LibraryArrival> Shows { get; } = new();

            /// <summary>
            /// Gets the new audiobooks.
            /// </summary>
            public List<LibraryArrival> Books { get; } = new();

            /// <summary>
            /// Gets how many new episodes there are: a file holding two is two.
            /// </summary>
            public int EpisodeCount => Episodes.Values.Sum(show => show.Episodes.Sum(episode => episode.Arrival.Count));

            /// <summary>
            /// Gets how many new things there are, for the flood guard.
            /// </summary>
            public int Total => EpisodeCount + Films.Count + Shows.Count + Books.Count;

            /// <summary>
            /// Adds a new episode under its show.
            /// </summary>
            /// <param name="show">The show.</param>
            /// <param name="episode">The episode's item.</param>
            /// <param name="arrival">The episode as a notice names it.</param>
            public void Add(Series show, Episode episode, LibraryArrival arrival)
            {
                if (!Episodes.TryGetValue(show.Id, out var entry))
                {
                    entry = (show, new List<NewEpisode>());
                    Episodes[show.Id] = entry;
                }

                entry.Episodes.Add(new NewEpisode(episode, arrival));
            }
        }

        /// <summary>
        /// A new episode: its item, for who can see it and who played it, and how a notice names it.
        /// </summary>
        /// <param name="Item">The episode's item.</param>
        /// <param name="Arrival">The episode as a notice names it.</param>
        private sealed record NewEpisode(Episode Item, LibraryArrival Arrival);
    }
}

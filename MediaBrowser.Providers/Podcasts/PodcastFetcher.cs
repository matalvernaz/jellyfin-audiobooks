using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Emby.Naming.Audio;
using Emby.Naming.Common;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Podcasts;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Fetches podcast episodes from their feeds into their folders, and keeps each podcast's standing order.
    /// </summary>
    /// <remarks>
    /// The folder is the podcast: a subscription placed for a feed the library
    /// does not hold yet makes a folder named for the show, writes a podcast.nfo
    /// carrying the feed so a private feed survives a library rebuild, and creates
    /// the item. Every pass then asks <see cref="PodcastFetchPlan"/> what the folder
    /// is missing and downloads it there, named the way the folder names files.
    /// Orders live in the server configuration under "podcasts", keyed by feed.
    /// </remarks>
    public sealed class PodcastFetcher : IPodcastFetcher, IDisposable
    {
        /// <summary>
        /// The name of the file a subscription leaves in a new folder.
        /// </summary>
        private const string NfoFileName = "podcast.nfo";

        /// <summary>
        /// The most imports, reading or finished, remembered at once.
        /// </summary>
        internal const int MostImportsKept = 4;

        /// <summary>
        /// How many added shows have their first read and fetch started at once after an import.
        /// </summary>
        internal const int ImportFetchesAtOnce = 2;

        /// <summary>
        /// The sentence for an import asked for while another is still being read.
        /// </summary>
        internal const string ImportAlreadyReading = "An import is already being read. Try again when it has finished.";

        /// <summary>
        /// The sentence for a feed that could not be read: in an import, and for a listener's add.
        /// </summary>
        internal const string FeedUnreadable = "The feed could not be read.";

        /// <summary>
        /// The sentence for a show already here and followed.
        /// </summary>
        internal const string HereAndFollowed = "Here and followed.";

        /// <summary>
        /// The sentence for a show already here whose owner stopped following it; the import never re-follows.
        /// </summary>
        internal const string HereNotFollowed = "Here, not followed.";

        /// <summary>
        /// The sentence for a server with no podcasts library to put a show in.
        /// </summary>
        internal const string NoPodcastsLibrary = "There is no podcasts library to put it in.";

        /// <summary>
        /// The sentence for an import stopped by an error the server did not expect.
        /// </summary>
        internal const string ImportStopped = "The import stopped because of an error on the server.";

        /// <summary>
        /// The sentence for a show in an import whose folder the server could not make or write; the rest of the file is still read.
        /// </summary>
        internal const string FolderNotMade = "The server could not make a folder for this show.";

        /// <summary>
        /// How long a finished import stays readable.
        /// </summary>
        internal static readonly TimeSpan ImportRetention = TimeSpan.FromMinutes(15);

        /// <summary>
        /// The fewest bytes a file can have and still be an episode. Below it is a
        /// download that never started or an error page saved under the name, and
        /// the entry counts as missing.
        /// </summary>
        public const long SmallestEpisodeBytes = 16 * 1024;

        /// <summary>
        /// How many passes may fail to get an entry before it is given up on.
        /// </summary>
        /// <remarks>
        /// Eight passes six hours apart is two days: long enough for a host to
        /// put a missing file back, short enough that a promo whose address was
        /// never going to work stops being knocked on.
        /// </remarks>
        private const int AttemptsBeforeGivingUp = 8;

        /// <summary>
        /// How many passes may be told the address is gone (404, 410) before the entry is given up on.
        /// </summary>
        /// <remarks>
        /// Two rather than one: a freshly published episode can answer 404 for
        /// an hour while its host's copies catch up.
        /// </remarks>
        private const int GoneAttemptsBeforeGivingUp = 2;

        /// <summary>
        /// The most episodes of one podcast that one pass fetches transcripts or chapters for.
        /// </summary>
        /// <remarks>
        /// A library's first pass has a back catalogue to fill in; spread over
        /// passes it costs nobody a burst of hundreds of downloads from one host.
        /// </remarks>
        private const int MostExtrasPerPass = 100;

        /// <summary>
        /// The longest label a feed may have.
        /// </summary>
        private const int MostLabelCharacters = 40;

        /// <summary>
        /// How many episodes a preview lists, of the newest and of what adding the show would download first.
        /// </summary>
        private const int MostPreviewed = 5;

        /// <summary>
        /// How long a preview's description may run before it is cut short.
        /// </summary>
        private const int MostPreviewCharacters = 2000;

        /// <summary>
        /// How long a transcript or chapter list that could not be fetched is left before it is tried again.
        /// </summary>
        private static readonly TimeSpan _extrasRetry = TimeSpan.FromDays(3);

        /// <summary>
        /// How long what Apple's directory answered a search with is used again before the directory is asked anew.
        /// </summary>
        private static readonly TimeSpan _searchKeptFor = TimeSpan.FromMinutes(10);

        /// <summary>
        /// When each episode's extras were last tried and failed, so a broken link is not retried every pass
        /// and does not hold up the episodes after it.
        /// </summary>
        private static readonly ConcurrentDictionary<string, DateTime> _extrasFailed = new(StringComparer.Ordinal);

        /// <summary>
        /// One reading of a podcast's folder at a time: the read a new podcast is
        /// given when it is added and the read after each fetch take turns.
        /// </summary>
        /// <remarks>
        /// Found sorting a new podcast into folders (2026-10-06): a fetch that
        /// finished in a second read the folder while the new podcast's own first
        /// read was still running, both took the four new folders for new, one
        /// removed a folder the other had just added, and every episode in it
        /// failed to save (SQLite: FOREIGN KEY constraint failed). Fetching into
        /// folders that already existed never showed it.
        /// </remarks>
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _reading = new();

        private readonly ILibraryManager _libraryManager;
        private readonly ILibraryMonitor _libraryMonitor;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private readonly IServerConfigurationManager _configurationManager;
        private readonly NamingOptions _namingOptions;
        private readonly ILyricManager _lyricManager;
        private readonly IChapterManager _chapterManager;
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly IPodcastPush _push;
        private readonly ILogger<PodcastFetcher> _logger;
        private readonly PodcastFeedClient _feeds;
        private readonly PodcastDownloader _downloader;
        private readonly ItunesPodcastCatalogue _catalogue;
        private readonly ConcurrentDictionary<Guid, Task> _inFlight = new();
        private readonly ConcurrentDictionary<Guid, bool> _again = new();

        /// <summary>
        /// Held while a pass is recorded as running or cleared away, so a pass
        /// cannot finish and clear itself before it has been recorded.
        /// </summary>
        /// <remarks>
        /// On a busy server a pass with nothing to fetch once finished in the
        /// moment between being started and being stored as running. Nothing was
        /// left to clear it, and the finished pass, stored as running, made every
        /// later request for that podcast do nothing until a restart: a backfill
        /// order and Get asked for nothing (rehearsal, 2026-10-06).
        /// </remarks>
        private readonly object _inFlightLock = new();
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

        /// <summary>
        /// Shows removed since the server started: a pass queued for one before it went is skipped, not run, for as
        /// long as the show is not back in the library.
        /// </summary>
        private readonly ConcurrentDictionary<Guid, bool> _removed = new();

        /// <summary>
        /// What Apple's directory answered each recent search with, by the words searched for: the directory asks
        /// that an address make no more than about twenty requests a minute, and the server is one address for
        /// everyone searching.
        /// </summary>
        private readonly ConcurrentDictionary<string, (DateTime At, IReadOnlyList<ItunesPodcast> Found)> _searches = new(StringComparer.Ordinal);
        private readonly object _configLock = new();

        /// <summary>
        /// One add at a time, from looking for the show's folder to placing its order: two adds of one title, or of
        /// one feed, must not both find the folder free. Held only while the show is placed, never while a feed is
        /// read.
        /// </summary>
        private readonly SemaphoreSlim _placing = new(1, 1);
        private readonly object _importLock = new();
        private readonly List<ImportJob> _imports = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFetcher"/> class.
        /// </summary>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="libraryMonitor">The library monitor, told about folders that gained files.</param>
        /// <param name="providerManager">The provider manager, asked to identify a new podcast.</param>
        /// <param name="fileSystem">The file system.</param>
        /// <param name="configurationManager">The configuration manager holding the orders.</param>
        /// <param name="namingOptions">The naming options, for which extensions are audio.</param>
        /// <param name="lyricManager">The lyric manager, which stores transcripts as timed lyrics.</param>
        /// <param name="chapterManager">The chapter manager, which stores a feed's chapters.</param>
        /// <param name="userManager">The user manager, for whose place in an episode to protect.</param>
        /// <param name="userDataManager">The user data manager, for where each listener is.</param>
        /// <param name="push">The new-episode notifications, told what each pass brought.</param>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public PodcastFetcher(
            ILibraryManager libraryManager,
            ILibraryMonitor libraryMonitor,
            IProviderManager providerManager,
            IFileSystem fileSystem,
            IServerConfigurationManager configurationManager,
            NamingOptions namingOptions,
            ILyricManager lyricManager,
            IChapterManager chapterManager,
            IUserManager userManager,
            IUserDataManager userDataManager,
            IPodcastPush push,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory)
        {
            ArgumentNullException.ThrowIfNull(loggerFactory);

            _libraryManager = libraryManager;
            _libraryMonitor = libraryMonitor;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
            _configurationManager = configurationManager;
            _namingOptions = namingOptions;
            _lyricManager = lyricManager;
            _chapterManager = chapterManager;
            _userManager = userManager;
            _userDataManager = userDataManager;
            _push = push;
            _logger = loggerFactory.CreateLogger<PodcastFetcher>();
            _feeds = new PodcastFeedClient(httpClientFactory, loggerFactory.CreateLogger<PodcastFeedClient>());
            _downloader = new PodcastDownloader(httpClientFactory, loggerFactory.CreateLogger<PodcastDownloader>());
            _catalogue = new ItunesPodcastCatalogue(httpClientFactory, loggerFactory.CreateLogger<ItunesPodcastCatalogue>());
        }

        /// <summary>
        /// Gets or sets the clock imports are timed and forgotten by. A test sets its own.
        /// </summary>
        internal TimeProvider Time { get; set; } = TimeProvider.System;

        /// <summary>
        /// Gets or sets how long a removal waits for a fetch of the show to finish. Well under the thirty seconds EchoFin
        /// waits for any answer, and enough for a first download of one episode. A test sets its own.
        /// </summary>
        internal TimeSpan RemovalWaitsFor { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Gets or sets what runs while a show is being placed, after its folder is looked for and before anything is
        /// made. Null on a server; a test pauses an add here to show that a second add waits its turn.
        /// </summary>
        internal Func<Task>? WhilePlacingAShow { get; set; }

        /// <summary>
        /// Gets or sets what is told of each add's wait for its turn to place a show, as the wait begins. Null on a
        /// server; a test sees that a second add had to wait while the first was placing.
        /// </summary>
        internal Action<Task>? WaitingForATurn { get; set; }

        private PodcastFetchConfiguration Configuration
            => _configurationManager.GetConfiguration<PodcastFetchConfiguration>(PodcastFetchConfigurationStore.Key);

        /// <inheritdoc />
        public async Task<PodcastFetchStatus> SubscribeAsync(string feedUrl, string? title, string? backfill, bool organize, bool skipTrailers, Guid? addedBy, bool keyholder, CancellationToken cancellationToken)
        {
            feedUrl = CheckedFeedUrl(feedUrl);
            var order = backfill is null ? null : PodcastBackfill.Parse(backfill);
            var (status, _, _) = await SubscribeCoreAsync(feedUrl, title, order, organize, skipTrailers, fetchNow: true, addedBy, keyholder, mayFollowAgain: keyholder, mayTakeOverAFolder: keyholder, cancellationToken).ConfigureAwait(false);
            return status;
        }

        /// <inheritdoc />
        public PodcastImportStatus StartImport(string opml, string? backfill, bool organize, bool skipTrailers, Guid? owner, bool keyholder)
        {
            var feeds = PodcastOpml.Parse(opml);
            var order = backfill is null ? null : PodcastBackfill.Parse(backfill);
            ImportJob job;
            lock (_importLock)
            {
                ForgetOldImports(makingRoom: true);
                if (_imports.Any(running => running.FinishedAt is null))
                {
                    throw new InvalidOperationException(ImportAlreadyReading);
                }

                job = new ImportJob(Guid.NewGuid().ToString("N"), feeds, order, organize, skipTrailers, Time.GetUtcNow().UtcDateTime, owner, keyholder);
                _imports.Add(job);
            }

            _logger.LogInformation("Podcast import {Import}: {Count} feed(s)", job.Id, feeds.Count);
            _ = Task.Run(() => RunImportAsync(job));
            return job.Snapshot();
        }

        /// <inheritdoc />
        public PodcastImportStatus? ImportStatus(string importId, Guid? asker, bool keyholder)
        {
            lock (_importLock)
            {
                ForgetOldImports(makingRoom: false);

                // An import lists the addresses of the feeds in somebody's file, and a
                // donor feed's address is a password: only its owner or a keyholder
                // may read it, and to anyone else it is not there.
                return _imports.FirstOrDefault(job => string.Equals(job.Id, importId, StringComparison.Ordinal)
                    && (keyholder || (job.Owner is { } owner && asker is { } who && owner.Equals(who))))?.Snapshot();
            }
        }

        /// <inheritdoc />
        public PodcastStanding Standing(Podcast podcast, Guid userId, bool keyholder)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            var sub = SubscriptionFor(podcast);
            var mine = sub.AddedBy is { } adder && adder.Equals(userId);
            return new PodcastStanding
            {
                Following = sub.Subscribed,
                AddedByMe = mine,
                CanChangeFollowing = keyholder || mine,
                CanRemove = keyholder || mine,
                SkipsTrailers = PodcastOrganizer.SkipsTrailers(sub.Routes),
                Cadence = sub.Cadence,
            };
        }

        /// <inheritdoc />
        public async Task<PodcastHandOverOutcome> SetAddedByAsync(Podcast podcast, Guid? userId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            // In turn with a removal or a fetch of the same show, and only briefly, as a
            // removal waits: a show is never handed to somebody while it is being removed,
            // and a removal asked for after this is judged by who added it now.
            var gate = _gates.GetOrAdd(podcast.Id, _ => new SemaphoreSlim(1, 1));
            if (!await gate.WaitAsync(RemovalWaitsFor, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogInformation("{Podcast} is not handed over: it is still downloading", podcast.Name);
                return PodcastHandOverOutcome.StillFetching;
            }

            try
            {
                return HandOverLocked(podcast, userId);
            }
            finally
            {
                gate.Release();
            }
        }

        private PodcastHandOverOutcome HandOverLocked(Podcast podcast, Guid? userId)
        {
            // Asked of the library itself, not of the copy the caller holds: a removal
            // that finished while this waited leaves that copy looking as it was.
            if (_libraryManager.GetItemById<Podcast>(podcast.Id) is null)
            {
                return PodcastHandOverOutcome.Gone;
            }

            Guid? before;
            lock (_configLock)
            {
                var configuration = Configuration;
                var sub = Stored(configuration, podcast);
                if (sub is null)
                {
                    // An order is placed by adding a show. Handing one over places none, so a
                    // show whose order a removal has just taken away does not get it back.
                    return PodcastHandOverOutcome.NoOrder;
                }

                before = sub.AddedBy;
                sub.AddedBy = userId;
                _configurationManager.SaveConfiguration(PodcastFetchConfigurationStore.Key, configuration);
            }

            _logger.LogInformation("{Podcast} now counts as added by {After}; it was {Before}", podcast.Name, AccountName(userId), AccountName(before));
            return PodcastHandOverOutcome.Changed;
        }

        /// <summary>
        /// An account's name for the log, its id when the server no longer has it, or "nobody".
        /// </summary>
        private string AccountName(Guid? userId)
        {
            if (userId is not { } id || id.IsEmpty())
            {
                return "nobody";
            }

            return _userManager.GetUserById(id)?.Username ?? id.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <inheritdoc />
        public async Task<PodcastRemovalOutcome> RemoveAsync(Podcast podcast, Guid userId, bool keyholder, Func<bool> someoneIsPlaying, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);
            ArgumentNullException.ThrowIfNull(someoneIsPlaying);

            // A pass under way finishes first, and none starts after: a pass for a
            // removed show would put its folder and its order back. A pass lasts
            // as long as its downloads take, and the person asking is waiting for
            // an answer, so past a short wait they are told it is downloading.
            var gate = _gates.GetOrAdd(podcast.Id, _ => new SemaphoreSlim(1, 1));
            if (!await gate.WaitAsync(RemovalWaitsFor, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogInformation("{Podcast} is not removed: it is still downloading", podcast.Name);
                return PodcastRemovalOutcome.StillFetching;
            }

            try
            {
                return RemoveLocked(podcast, userId, keyholder, someoneIsPlaying);
            }
            finally
            {
                gate.Release();
            }
        }

        private PodcastRemovalOutcome RemoveLocked(Podcast podcast, Guid userId, bool keyholder, Func<bool> someoneIsPlaying)
        {
            var sub = SubscriptionFor(podcast);
            if (!keyholder && !(sub.AddedBy is { } adder && adder.Equals(userId)))
            {
                return PodcastRemovalOutcome.NotYours;
            }

            var libraryPath = PodcastsLibraryPath();
            if (libraryPath is null || string.IsNullOrWhiteSpace(podcast.Path) || !IsInside(podcast.Path, libraryPath))
            {
                return PodcastRemovalOutcome.OutsideTheLibrary;
            }

            // Only what the server fetched for this show goes. A file filed by hand,
            // or one the library has not taken in yet, stops the whole removal
            // rather than going with it: folder names and what is in them are
            // somebody's work.
            var fetched = new HashSet<string>(sub.Fetched ?? Array.Empty<string>(), StringComparer.Ordinal);
            if (Directory.Exists(podcast.Path))
            {
                // From the database, not the podcast's cached children: the copy
                // asked to remove the show may have read its folder before the
                // last pass fetched into it.
                var episodes = new Dictionary<string, PodcastEpisode>(StringComparer.Ordinal);
                var held = _libraryManager.GetItemList(new InternalItemsQuery
                    {
                        IncludeItemTypes = [BaseItemKind.PodcastEpisode],
                        AncestorIds = [podcast.Id],
                        Recursive = true,
                        DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(true),
                    });
                foreach (var episode in held.OfType<PodcastEpisode>())
                {
                    if (!string.IsNullOrEmpty(episode.Path))
                    {
                        episodes.TryAdd(episode.Path, episode);
                    }
                }

                foreach (var file in Directory.EnumerateFiles(podcast.Path, "*", SearchOption.AllDirectories))
                {
                    if (!AudioFileParser.IsAudioFile(file, _namingOptions))
                    {
                        continue;
                    }

                    if (!episodes.TryGetValue(file, out var episode)
                        || episode.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey) is not { } entryId
                        || !fetched.Contains(entryId))
                    {
                        _logger.LogInformation("{Podcast} is not removed: {File} is not an episode the server fetched for it", podcast.Name, Path.GetFileName(file));
                        return PodcastRemovalOutcome.HoldsOtherFiles;
                    }
                }
            }

            // Asked last, with nothing between it and the removal: whoever asked
            // to remove the show was told nobody was playing it before the wait
            // for its fetch, and somebody may have started since.
            if (someoneIsPlaying())
            {
                _logger.LogInformation("{Podcast} is not removed: somebody is playing it", podcast.Name);
                return PodcastRemovalOutcome.SomeoneIsPlaying;
            }

            _removed[podcast.Id] = true;
            _libraryManager.DeleteItem(podcast, new DeleteOptions { DeleteFileLocation = true }, true);
            lock (_configLock)
            {
                var configuration = Configuration;
                var stored = Stored(configuration, podcast);
                if (stored is not null)
                {
                    configuration.Subscriptions = configuration.Subscriptions.Where(order => !ReferenceEquals(order, stored)).ToArray();
                    _configurationManager.SaveConfiguration(PodcastFetchConfigurationStore.Key, configuration);
                }
            }

            // Nobody is told about it again, and adding it back (into the same folder, so with
            // the same id) starts with nobody told rather than its old listeners.
            try
            {
                _push.ForgetShow(podcast.Id);
            }
            catch (PodcastPushUnavailableException)
            {
                // The notification settings said why; the show is gone from the library either way.
            }

            _logger.LogInformation("{Podcast} removed, with its folder, by {Who}", podcast.Name, keyholder ? "a keyholder" : "the person who added it");
            return PodcastRemovalOutcome.Removed;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<PodcastSearchResult>> SearchAsync(string term, CancellationToken cancellationToken)
        {
            var key = (term ?? string.Empty).Trim().ToLowerInvariant();
            if (key.Length == 0)
            {
                return Array.Empty<PodcastSearchResult>();
            }

            var now = Time.GetUtcNow().UtcDateTime;
            if (!_searches.TryGetValue(key, out var kept) || now - kept.At > _searchKeptFor)
            {
                kept = (now, await _catalogue.SearchAsync(key, cancellationToken).ConfigureAwait(false));

                // An empty answer is not kept: the directory answers nothing when it
                // could not be asked, as when it is busy, as well as when it found
                // nothing, and a failure must not stand for ten minutes.
                if (kept.Found.Count > 0)
                {
                    _searches[key] = kept;
                }

                foreach (var stale in _searches.Where(search => now - search.Value.At > _searchKeptFor).Select(search => search.Key).ToList())
                {
                    _searches.TryRemove(stale, out _);
                }
            }

            // Whether each is here is worked out afresh: a show added a minute ago is here now.
            var here = HereByCanonicalFeed();
            return kept.Found.Select(found => new PodcastSearchResult
            {
                Title = found.CollectionName,
                Author = found.ArtistName,
                ArtworkUrl = string.IsNullOrEmpty(found.ArtworkUrl600) ? found.ArtworkUrl100 : found.ArtworkUrl600,
                FeedUrl = found.FeedUrl,
                EpisodeCount = found.TrackCount,
                Genre = found.PrimaryGenreName,
                AlreadyHereId = here.TryGetValue(PodcastFeedUrls.Canonical(found.FeedUrl), out var id) ? id : null,
            }).ToList();
        }

        /// <inheritdoc />
        public async Task<PodcastPreview?> PreviewFeedAsync(string feedUrl, bool skipTrailers, CancellationToken cancellationToken)
        {
            feedUrl = CheckedFeedUrl(feedUrl);
            if (PodcastFeedUrls.AddressProblem(feedUrl) is { } problem)
            {
                throw new ArgumentException(problem, nameof(feedUrl));
            }

            var feed = await _feeds.GetAsync(feedUrl, cancellationToken).ConfigureAwait(false);
            if (feed is null)
            {
                return null;
            }

            var first = FirstDownloadOf(feedUrl, feed, skipTrailers);
            // The parser has made the feed's description Markdown already.
            var description = feed.Description;
            var here = FindByFeed(feedUrl) ?? FindByCanonicalFeed(PodcastFeedUrls.Canonical(feedUrl));
            return new PodcastPreview
            {
                Title = feed.Title,
                Author = feed.Author,
                Description = description is { Length: > MostPreviewCharacters } ? description[..MostPreviewCharacters].TrimEnd() + "…" : description,
                ArtworkUrl = feed.ImageUrl,
                IsSerial = feed.IsSerial,
                EpisodeCount = feed.Episodes.Count,
                FirstDownload = first.Select(PreviewEpisode).ToArray(),
                Newest = feed.Episodes.OrderByDescending(entry => entry.PublishedAt ?? DateTime.MinValue).Take(MostPreviewed).Select(PreviewEpisode).ToArray(),
                AlreadyHereId = here?.Id,
                Cadence = PodcastCadences.Of(feed.Episodes, Time.GetUtcNow().UtcDateTime),
            };
        }

        /// <summary>
        /// What the first pass of an add would fetch, worked out the way that pass works it out.
        /// </summary>
        /// <remarks>
        /// Everyone's add from the app is sorted into folders, so the show is planned with the routes that add gives it:
        /// what they keep out, a trailer or an announcement when the add keeps them out, is not named. The folder is the
        /// one the add would make, a path only: nothing is created and nothing on disk is read.
        /// </remarks>
        /// <param name="feedUrl">The feed's address.</param>
        /// <param name="feed">The feed, read.</param>
        /// <param name="skipTrailers">Whether the add keeps the show's trailers and announcements out.</param>
        /// <returns>The entries, in the order the pass would fetch them.</returns>
        private IReadOnlyList<PodcastFeedEpisode> FirstDownloadOf(string feedUrl, PodcastFeed feed, bool skipTrailers)
        {
            // Named as an add names a show nobody gave a title.
            var name = (feed.Title ?? string.Empty).Trim();
            var order = PodcastBackfill.FirstDownload(feed.IsSerial);
            var now = Time.GetUtcNow().UtcDateTime;
            var libraryPath = feed.Episodes.Count > 0 ? PodcastsLibraryPath() : null;
            var folderName = PodcastFileNames.Folder(name);
            if (libraryPath is null || folderName.Length == 0)
            {
                // No add could be made of it, or there is nothing in it.
                return PodcastFetchPlan.Decide(feed.Episodes, Array.Empty<PodcastLocalFile>(), name, order, now, false, MostPreviewed).Entries;
            }

            var routes = PodcastOrganizer.WithTrailers(PodcastOrganizer.Plan(feed.Episodes, name).Routes, skipTrailers);
            var sources = PodcastSources.Merge(new[] { (new PodcastFeedSource { Url = feedUrl }, (PodcastFeed?)feed) }, name);
            return PodcastFetchPlanner.Plan(
                sources,
                Array.Empty<PodcastLocalFile>(),
                name,
                Path.Combine(libraryPath, folderName),
                order,
                now,
                false,
                MostPreviewed,
                0,
                null,
                null,
                Array.Empty<PodcastWantedEntry>(),
                routes,
                _ => Array.Empty<string>()).Decision.Entries;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            // The per-show gates live as long as the server does, as they always have;
            // only the placing lock is this class's own to let go.
            _placing.Dispose();
        }

        /// <summary>
        /// Starts an import as a keyholder with nobody's name on it, as the tests start one.
        /// </summary>
        /// <param name="opml">The file's text.</param>
        /// <param name="backfill">How much of each new show's back catalogue to fetch first, or null for the first download.</param>
        /// <param name="organize">Whether each show new to the library is sorted into folders.</param>
        /// <returns>The import as it starts.</returns>
        internal PodcastImportStatus StartImport(string opml, string? backfill, bool organize) => StartImport(opml, backfill, organize, true, null, true);

        /// <summary>
        /// How far an import has got, asked as a keyholder, as the tests ask.
        /// </summary>
        /// <param name="importId">The import's id.</param>
        /// <returns>The import, or null when the server no longer has it.</returns>
        internal PodcastImportStatus? ImportStatus(string importId) => ImportStatus(importId, null, true);

        private static string CheckedFeedUrl(string? feedUrl)
        {
            feedUrl = (feedUrl ?? string.Empty).Trim();
            if (feedUrl.Length == 0 || !Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException(PodcastFeedUrls.NotAWebAddress, nameof(feedUrl));
            }

            return feedUrl;
        }

        /// <summary>
        /// Places an order for a feed, creating the podcast's folder and item if the library lacks them.
        /// </summary>
        /// <param name="feedUrl">The feed's address, checked.</param>
        /// <param name="title">The podcast's name, or null to take the feed's.</param>
        /// <param name="order">How much of the back catalogue to fetch first, or null for the first download (<see cref="PodcastBackfill.FirstDownload"/>).</param>
        /// <param name="organize">Whether a podcast new to the library is sorted into folders.</param>
        /// <param name="skipTrailers">Whether a new order keeps the show's trailers and announcements out, sorted or not.</param>
        /// <param name="fetchNow">Whether the new podcast's first read and fetch start at once. An import starts them itself, a few at a time, once every feed is decided.</param>
        /// <param name="addedBy">Who is adding the show, kept on a new order so they may stop following it or remove it; null for nobody in particular.</param>
        /// <param name="keyholder">Whether the person adding it is a keyholder: only a keyholder's order of a feed that cannot be read stands.</param>
        /// <param name="mayFollowAgain">Whether an add of a show already here may follow it again and apply its choice of episodes: a keyholder's single add, as it always could. A listener's add and an import leave the show as it is.</param>
        /// <param name="mayTakeOverAFolder">Whether the show may move into a folder of its name already here, giving that folder's show this feed: a keyholder's single add, as it always could. A listener's add and an import never do.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The podcast's standing, the podcast, and whether it was here already, placed before this add or while it waited its turn.</returns>
        private async Task<(PodcastFetchStatus Status, Podcast Podcast, bool WasHere)> SubscribeCoreAsync(string feedUrl, string? title, PodcastBackfill? order, bool organize, bool skipTrailers, bool fetchNow, Guid? addedBy, bool keyholder, bool mayFollowAgain, bool mayTakeOverAFolder, CancellationToken cancellationToken)
        {
            var existing = FindByFeed(feedUrl) ?? FindByCanonicalFeed(PodcastFeedUrls.Canonical(feedUrl));
            if (existing is not null)
            {
                return await AlreadyHereAsync(existing, order, mayFollowAgain, cancellationToken).ConfigureAwait(false);
            }

            var feed = await _feeds.GetAsync(feedUrl, cancellationToken).ConfigureAwait(false);
            if (feed is null && !keyholder)
            {
                // A keyholder's order with a title stands whether or not its feed
                // answers today. A listener's would give everyone an empty show for
                // an address that may be mistyped.
                throw new ArgumentException(FeedUnreadable, nameof(feedUrl));
            }

            var name = (title ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                name = (feed?.Title ?? string.Empty).Trim();
            }

            if (feed is null && name.Length == 0)
            {
                throw new ArgumentException("That address is not a podcast feed.", nameof(feedUrl));
            }

            var libraryPath = PodcastsLibraryPath() ?? throw new InvalidOperationException(NoPodcastsLibrary);
            var folderName = PodcastFileNames.Folder(name);
            if (folderName.Length == 0)
            {
                throw new ArgumentException("The podcast has no usable name.", nameof(title));
            }

            Podcast? podcast = null;
            var folderPath = string.Empty;
            var created = false;
            PodcastOrganizePlan? plan = null;
            var chosen = order ?? PodcastBackfill.FirstDownload(feed?.IsSerial ?? false);
            var turn = _placing.WaitAsync(cancellationToken);
            WaitingForATurn?.Invoke(turn);
            await turn.ConfigureAwait(false);
            try
            {
                // Looked for again now that it is this add's turn: another add of
                // this feed may have placed it while the feed was being read.
                existing = FindByFeed(feedUrl) ?? FindByCanonicalFeed(PodcastFeedUrls.Canonical(feedUrl));
                if (existing is null)
                {
                    var existingFolder = ExistingFolder(libraryPath, name);
                    if (existingFolder is not null && !mayTakeOverAFolder)
                    {
                        // A listener's show, or an imported one, never moves into a
                        // folder of its name already here: the add would give that
                        // folder's show this feed and fetch into it, and the folder may
                        // hold a show filed by hand. A show with this very feed was
                        // looked for above, in this add's turn, so whatever is here is
                        // something else.
                        throw new ArgumentException(
                            _libraryManager.FindByPath(existingFolder, true) is Podcast
                                ? "A show called " + name + " is already here under another feed."
                                : FolderNotKnownYet(Path.GetFileName(existingFolder)),
                            nameof(feedUrl));
                    }

                    if (WhilePlacingAShow is { } pause)
                    {
                        await pause().ConfigureAwait(false);
                    }

                    folderPath = existingFolder ?? Path.Combine(libraryPath, folderName);
                    created = !Directory.Exists(folderPath);
                    if (created)
                    {
                        Directory.CreateDirectory(folderPath);
                        GiveFolderItsParentsOwner(folderPath, libraryPath);
                    }

                    WriteNfo(folderPath, Path.GetFileName(folderPath), feedUrl);

                    podcast = await EnsureItemAsync(folderPath, libraryPath, feedUrl, cancellationToken).ConfigureAwait(false);

                    // Sorted into folders only while there is nothing to sort around:
                    // a folder that already holds episodes was filed by somebody, and
                    // routes would split what arrives from what is there.
                    if (organize && feed is { Episodes.Count: > 0 } && !HoldsAudio(folderPath))
                    {
                        plan = PodcastOrganizer.Plan(feed.Episodes, name);
                    }

                    // The choice about trailers holds whether or not the show is
                    // sorted: kept out, they are the two routes put first; let in,
                    // a sorted show's routes go without them and file a trailer in
                    // its season like any episode.
                    var routes = PodcastOrganizer.WithTrailers(plan?.Routes, skipTrailers);
                    PodcastFiling.Validate(routes);
                    CreateOrder(podcast, addedBy, sub =>
                    {
                        sub.Backfill = chosen.ToString();
                        sub.LastError = null;
                        if (routes.Length > 0)
                        {
                            sub.Routes = routes;
                        }

                        if (plan is not null)
                        {
                            sub.Organized = true;
                        }
                    });
                }
            }
            finally
            {
                _placing.Release();
            }

            if (existing is not null)
            {
                return await AlreadyHereAsync(existing, order, mayFollowAgain, cancellationToken).ConfigureAwait(false);
            }

            if (plan is not null)
            {
                _logger.LogInformation(
                    "{Podcast}: sorted into folders{BySeason}{Series}",
                    name,
                    plan.BySeason ? " by season" : string.Empty,
                    plan.Series.Count == 0 ? string.Empty : ", with a folder each for " + string.Join(", ", plan.Series));
            }

            if (fetchNow)
            {
                _ = ReadNewPodcastAsync(podcast!);
                FetchSoon(podcast!);
            }

            _logger.LogInformation("Subscribed to {Feed} as {Folder} ({Order}; trailers and announcements {Trailers})", PodcastFeedClient.Describe(feedUrl), folderPath, chosen.Kind == PodcastBackfillKind.None ? "new episodes" : chosen.ToString(), skipTrailers ? "kept out" : "let in");
            var status = await StatusAsync(podcast!, cancellationToken).ConfigureAwait(false);
            status.Created = created;
            return (status, podcast!, false);
        }

        /// <summary>
        /// The answer to an add of a show already here.
        /// </summary>
        /// <remarks>
        /// Following a show already here is for a keyholder or the person who added it. A keyholder's single add
        /// follows it again, as it always has, with any choice of episodes they made; anyone else adding it, and any
        /// import, is told it is here, and nothing about its order changes: not whether it is followed, not what it
        /// fetches, and no fetch is queued for it.
        /// </remarks>
        /// <param name="existing">The show.</param>
        /// <param name="order">What the add asked to fetch first, or null.</param>
        /// <param name="mayFollowAgain">Whether this add may follow the show again and apply its choice.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The show's standing, the show, and that it was here.</returns>
        private async Task<(PodcastFetchStatus Status, Podcast Podcast, bool WasHere)> AlreadyHereAsync(Podcast existing, PodcastBackfill? order, bool mayFollowAgain, CancellationToken cancellationToken)
        {
            if (mayFollowAgain)
            {
                Upsert(existing, sub =>
                {
                    sub.Subscribed = true;
                    sub.SubscribedAt ??= DateTime.UtcNow;
                    if (order is { Kind: not PodcastBackfillKind.None })
                    {
                        sub.Backfill = order.ToString();
                    }
                });
                FetchSoon(existing);
            }

            var found = await StatusAsync(existing, cancellationToken).ConfigureAwait(false);
            found.Created = false;
            return (found, existing, true);
        }

        // MARK: An OPML import

        /// <summary>
        /// Forgets finished imports past their time, and, when a new one is about to be kept, the oldest finished ones beyond the count.
        /// </summary>
        /// <param name="makingRoom">Whether a new import is about to be added, which is the only time the count evicts: a look at an old import must never be what forgets another.</param>
        private void ForgetOldImports(bool makingRoom)
        {
            var now = Time.GetUtcNow().UtcDateTime;
            _imports.RemoveAll(job => job.FinishedAt is { } finished && now - finished > ImportRetention);
            while (makingRoom && _imports.Count >= MostImportsKept)
            {
                var oldestFinished = _imports.FirstOrDefault(job => job.FinishedAt is not null);
                if (oldestFinished is null)
                {
                    break;
                }

                _imports.Remove(oldestFinished);
            }
        }

        private async Task RunImportAsync(ImportJob job)
        {
            var added = new List<Podcast>();
            try
            {
                foreach (var feed in job.Feeds)
                {
                    var podcast = await DecideImportFeedAsync(job, feed).ConfigureAwait(false);
                    if (podcast is not null)
                    {
                        added.Add(podcast);
                    }

                    job.Decided();
                }

                job.Finish(null, Time.GetUtcNow().UtcDateTime);
            }
            catch (InvalidOperationException ex) when (string.Equals(ex.Message, NoPodcastsLibrary, StringComparison.Ordinal))
            {
                // Only the library going missing, which this class throws with
                // exactly this sentence. Any other InvalidOperationException (an
                // item that will not resolve, a library folder not scanned yet) is
                // a fault, and goes below to be named in the log.
                job.Finish(NoPodcastsLibrary, Time.GetUtcNow().UtcDateTime);
            }
            catch (Exception ex)
            {
                // Named and placed, never quoted: its message can carry an address.
                _logger.LogError("Podcast import {Import} stopped: {Error} {Where}", job.Id, ex.GetType().Name, ex.StackTrace);
                job.Finish(ImportStopped, Time.GetUtcNow().UtcDateTime);
            }
            finally
            {
                _logger.LogInformation(
                    "Podcast import {Import} {State}: {Added} added, {Here} already here, {Refused} refused",
                    job.Id,
                    job.State,
                    added.Count,
                    job.Count(ImportFeed.AlreadyHereOutcome),
                    job.Count(ImportFeed.RefusedOutcome));
                // Whatever the job ended in: the shows that were added get their first read and fetch.
                await StartImportedFetchesAsync(job, added).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Decides one feed of an import: refused, already here, or added, in which case the podcast is returned.
        /// </summary>
        private async Task<Podcast?> DecideImportFeedAsync(ImportJob job, ImportFeed feed)
        {
            var problem = PodcastFeedUrls.AddressProblem(feed.Url);
            if (problem is not null)
            {
                job.Refuse(feed, problem);
                return null;
            }

            var here = FindByCanonicalFeed(feed.Url);
            if (here is not null)
            {
                job.AlreadyHere(feed, here.Id, SubscriptionFor(here).Subscribed ? HereAndFollowed : HereNotFollowed, here.Name);
                return null;
            }

            // Read before anything is written: an order placed with a title is kept
            // whether or not its feed answers, which is right for a person adding
            // one show and wrong for a file of fifty.
            var read = await _feeds.GetAsync(feed.Url, CancellationToken.None).ConfigureAwait(false);
            if (read is null)
            {
                job.Refuse(feed, FeedUnreadable);
                return null;
            }

            // Named by its own feed, just read. The file's name for a show is what the
            // app it came from showed, and some apps put the show's description there
            // (a file of 66 did, 2026-10-29), so it names only a feed with no title of
            // its own. The row says this name from here on.
            var name = (read.Title ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                name = feed.Title;
            }

            job.Named(feed, name);
            var libraryPath = PodcastsLibraryPath() ?? throw new InvalidOperationException(NoPodcastsLibrary);
            var folder = ExistingFolder(libraryPath, name);
            if (folder is not null)
            {
                // The subscribe would reuse the folder, give its item this feed and
                // fetch into it. That is right only for this feed's own show, and a
                // folder the library has not scanned yet, or holds as something
                // other than a podcast, cannot be shown to be that: it may be an
                // earlier show waiting for a scan, or one filed by hand.
                var holder = _libraryManager.FindByPath(folder, true) as Podcast;
                if (holder is null)
                {
                    job.Refuse(feed, FolderNotKnownYet(Path.GetFileName(folder)));
                    return null;
                }

                if (!SameFeed(holder.FeedUrl, feed.Url))
                {
                    job.Refuse(feed, "A show called " + name + " is already here under another feed.");
                    return null;
                }
            }

            try
            {
                var (status, podcast, wasHere) = await SubscribeCoreAsync(feed.Url, name.Length > 0 ? name : null, job.Order ?? PodcastBackfill.FirstDownload(read.IsSerial), job.Organize, job.SkipTrailers, fetchNow: false, job.Owner, job.Keyholder, mayFollowAgain: false, mayTakeOverAFolder: false, CancellationToken.None).ConfigureAwait(false);
                if (wasHere)
                {
                    // Placed by another add while this import waited its turn: left as
                    // it is, as the look for it above would have left it.
                    job.AlreadyHere(feed, podcast.Id, SubscriptionFor(podcast).Subscribed ? HereAndFollowed : HereNotFollowed, podcast.Name);
                    return null;
                }

                job.Added(feed, status.ItemId, status.Name);
                return podcast;
            }
            catch (ArgumentException ex)
            {
                job.Refuse(feed, ex.Message);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder the disk will not make, or will not let the server write, is
                // this show's trouble and not the file's: it is refused and the rest are
                // still read. Named and placed, never quoted: its message can carry a path.
                _logger.LogError("Podcast import {Import}: {Podcast} could not be placed: {Error} {Where}", job.Id, name, ex.GetType().Name, ex.StackTrace);
                job.Refuse(feed, FolderNotMade);
                return null;
            }
        }

        /// <summary>
        /// Every podcast in the library, by its feed's canonical address.
        /// </summary>
        /// <returns>Their ids.</returns>
        private Dictionary<string, Guid> HereByCanonicalFeed()
        {
            var here = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var podcast in _libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Podcast], Recursive = true }).OfType<Podcast>())
            {
                if (!string.IsNullOrWhiteSpace(podcast.FeedUrl))
                {
                    here.TryAdd(PodcastFeedUrls.Canonical(podcast.FeedUrl), podcast.Id);
                }
            }

            return here;
        }

        /// <summary>
        /// The podcast whose feed is this one under any spelling, or null.
        /// </summary>
        private Podcast? FindByCanonicalFeed(string canonicalUrl)
        {
            return _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Podcast],
                Recursive = true,
            }).OfType<Podcast>().FirstOrDefault(podcast => string.Equals(PodcastFeedUrls.Canonical(podcast.FeedUrl), canonicalUrl, StringComparison.Ordinal));
        }

        /// <summary>
        /// Starts the added shows' first read and fetch, a few at a time, each on its own so one failing stops none of the others.
        /// </summary>
        private async Task StartImportedFetchesAsync(ImportJob job, IReadOnlyList<Podcast> added)
        {
            using var atOnce = new SemaphoreSlim(ImportFetchesAtOnce, ImportFetchesAtOnce);
            var starts = added.Select(async podcast =>
            {
                await atOnce.WaitAsync().ConfigureAwait(false);
                try
                {
                    job.FetchStarted();
                    await ReadNewPodcastAsync(podcast).ConfigureAwait(false);
                    FetchSoon(podcast);
                    if (InFlight(podcast.Id) is { } pass)
                    {
                        await pass.ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Podcast import {Import}: the first fetch of {Feed} could not start: {Error}", job.Id, PodcastFeedClient.Describe(podcast.FeedUrl), ex.GetType().Name);
                }
                finally
                {
                    atOnce.Release();
                }
            }).ToList();
            await Task.WhenAll(starts).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<PodcastFetchStatus> SetSubscriptionAsync(Podcast podcast, bool? subscribed, string? backfill, int? keep, PodcastRoute[]? routes, PodcastFeedSource[]? feeds, PodcastHeldBy[]? heldBy, bool? skipTrailers, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            if (keep < 0)
            {
                throw new ArgumentException("The number of episodes to keep cannot be negative.", nameof(keep));
            }

            if (routes is not null)
            {
                PodcastFiling.Validate(routes);
            }

            var current = SubscriptionFor(podcast);
            var list = feeds is null ? null : await CheckFeedsAsync(podcast, current, feeds, cancellationToken).ConfigureAwait(false);
            PodcastFiling.ValidateFeeds(
                routes ?? current.Routes ?? Array.Empty<PodcastRoute>(),
                (list ?? current.Feeds ?? Array.Empty<PodcastFeedSource>()).Select(feed => feed.Label));

            var order = backfill is null ? null : PodcastBackfill.Parse(backfill);
            var holders = heldBy is null ? null : await CheckHeldByAsync(podcast, current, heldBy, cancellationToken).ConfigureAwait(false);
            Upsert(podcast, sub =>
            {
                if (subscribed.HasValue)
                {
                    sub.Subscribed = subscribed.Value;
                    if (subscribed.Value)
                    {
                        sub.SubscribedAt ??= DateTime.UtcNow;
                    }
                }

                if (order is not null)
                {
                    sub.Backfill = order.ToString();
                    if (order.Kind != PodcastBackfillKind.None)
                    {
                        // Asking for the back catalogue again is asking for the
                        // entries given up on as well.
                        ResetMisses(sub);
                    }
                }

                if (keep.HasValue)
                {
                    sub.Keep = keep.Value;
                }

                if (routes is not null)
                {
                    sub.Routes = routes;
                }

                if (skipTrailers.HasValue)
                {
                    // After any routes sent with it: the switch is about its own two
                    // routes, and every other route stays where it is.
                    sub.Routes = PodcastOrganizer.WithTrailers(sub.Routes, skipTrailers.Value);
                }

                if (list is not null)
                {
                    sub.Feeds = list;
                }

                if (holders is not null)
                {
                    sub.HeldBy = holders;
                }
            });

            if (holders is not null)
            {
                _logger.LogInformation("{Podcast}: {Count} entry(ies) held by episodes under names of their own", podcast.Name, holders.Length);
            }

            if (list is not null)
            {
                _logger.LogInformation(
                    "{Podcast}: episodes come from {Count} feed(s): {Feeds}",
                    podcast.Name,
                    list.Length == 0 ? 1 : list.Length,
                    list.Length == 0 ? "its own" : string.Join(", ", list.Select(feed => feed.Label + " (" + PodcastFeedClient.Describe(feed.Url) + ")")));
            }

            if (skipTrailers.HasValue)
            {
                _logger.LogInformation("{Podcast}: trailers and announcements {Choice}", podcast.Name, skipTrailers.Value ? "kept out" : "let in");
            }

            // Letting trailers in may make one due that the rules kept out until now.
            if (subscribed == true || keep > 0 || order?.Kind is PodcastBackfillKind.All or PodcastBackfillKind.Latest || skipTrailers == false)
            {
                FetchSoon(podcast);
            }

            return await StatusAsync(podcast, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<PodcastFetchPreview> PreviewAsync(Podcast podcast, bool? followed, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            var sub = SubscriptionFor(podcast);
            if (followed is { } assumed && assumed != sub.Subscribed)
            {
                // What resuming a paused podcast would bring, before it is resumed:
                // a copy of the order, never stored.
                sub = new PodcastSubscription
                {
                    FeedUrl = sub.FeedUrl,
                    ItemId = sub.ItemId,
                    Subscribed = assumed,
                    Backfill = sub.Backfill,
                    SubscribedAt = sub.SubscribedAt ?? (assumed ? DateTime.UtcNow : null),
                    FollowedTo = sub.FollowedTo,
                    Keep = sub.Keep,
                    Missed = sub.Missed,
                    Routes = sub.Routes,
                    Feeds = sub.Feeds,
                    Wanted = sub.Wanted,
                    HeldBy = sub.HeldBy,
                    Asks = sub.Asks,
                };
            }

            var preview = new PodcastFetchPreview { ItemId = podcast.Id, Name = podcast.Name, Reason = string.Empty };
            var sources = await LoadAsync(podcast, sub, cancellationToken).ConfigureAwait(false);
            if (sources is null || sources.Feeds.All(feed => feed.Feed is null) || string.IsNullOrWhiteSpace(podcast.Path))
            {
                preview.Reason = "The feed could not be read.";
                return preview;
            }

            PodcastBackfill.TryParse(sub.Backfill, out var order);
            var (retry, skip) = Misses(sub);
            var plan = Plan(podcast, sub, sources, LocalFiles(podcast), order, retry, skip, Configuration.MostPerPass);
            preview.InFeed = sources.Entries.Count;
            preview.OnDisk = plan.Decision.Present;
            preview.Excluded = plan.Excluded.Count;
            preview.Entries = plan.Describe(podcast.Path).ToArray();
            preview.Reason = plan.Decision.Reason;
            return preview;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<PodcastFeedEntrySummary>> EntriesAsync(Podcast podcast, Guid userId, bool? held, string? folder, bool? excluded, bool keyholder, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            var sub = SubscriptionFor(podcast);
            var sources = await LoadAsync(podcast, sub, cancellationToken).ConfigureAwait(false);
            if (sources is null || sources.Feeds.All(feed => feed.Feed is null) || string.IsNullOrWhiteSpace(podcast.Path))
            {
                return Array.Empty<PodcastFeedEntrySummary>();
            }

            PodcastBackfill.TryParse(sub.Backfill, out var order);
            var (retry, skip) = Misses(sub);
            var plan = Plan(podcast, sub, sources, LocalFiles(podcast), order, retry, skip, int.MaxValue);

            // Asked for by this listener and still wanted: not yet fetched, not
            // given up on. Ids as the feed list gives them.
            var byId = EntriesById(sources.Entries);
            string KeyOf(string id) => byId.TryGetValue(id.Trim(), out var entry) && entry.Key is { } key ? key : id.Trim();
            var wanted = (sub.Wanted ?? Array.Empty<PodcastWantedEntry>())
                .Where(asked => !string.IsNullOrWhiteSpace(asked.Id))
                .Select(asked => KeyOf(asked.Id))
                .ToHashSet(StringComparer.Ordinal);
            var mine = userId.IsEmpty()
                ? new HashSet<string>(StringComparer.Ordinal)
                : (sub.Asks ?? Array.Empty<PodcastAsk>())
                    .Where(ask => ask.AskedBy.Equals(userId) && !string.IsNullOrWhiteSpace(ask.EntryId))
                    .Select(ask => KeyOf(ask.EntryId))
                    .ToHashSet(StringComparer.Ordinal);

            var entries = plan.Entries(podcast.Path, sub.Routes ?? Array.Empty<PodcastRoute>(), key => mine.Contains(key) && wanted.Contains(key));
            var listed = PodcastFetchPlanResult.Filter(entries, held, folder, excluded);

            // What the show's rules keep out is not on offer to a listener, not even
            // to see: whoever adds a show chooses whether its trailers can be seen
            // or downloaded. One already here stays listed.
            return keyholder ? listed : listed.Where(entry => !entry.Excluded || entry.Held).ToList();
        }

        /// <inheritdoc />
        public async Task<PodcastEntryNotes?> NotesAsync(Podcast podcast, string entryId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            if (string.IsNullOrWhiteSpace(entryId))
            {
                return null;
            }

            var sources = await LoadAsync(podcast, SubscriptionFor(podcast), cancellationToken).ConfigureAwait(false);
            if (sources is null || !EntriesById(sources.Entries).TryGetValue(entryId.Trim(), out var entry))
            {
                return null;
            }

            // The same Markdown the fetch writes to the episode's overview.
            return new PodcastEntryNotes { Id = entry.Key, Overview = entry.Description ?? string.Empty };
        }

        /// <inheritdoc />
        public async Task<PodcastFetchStatus> AskForAsync(Podcast podcast, IReadOnlyList<PodcastWantedEntry> entries, Guid askedBy, bool keyholder, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);
            ArgumentNullException.ThrowIfNull(entries);

            foreach (var asked in entries)
            {
                PodcastFiling.ValidatePlacement(asked);
            }

            var sub = SubscriptionFor(podcast);
            var sources = await LoadAsync(podcast, sub, cancellationToken).ConfigureAwait(false);
            if (sources is null || sources.Feeds.All(feed => feed.Feed is null))
            {
                throw new ArgumentException("The podcast's feeds could not be read, so nothing can be asked for now.", nameof(entries));
            }

            var byId = EntriesById(sources.Entries);
            var unknown = entries.Where(asked => !byId.ContainsKey(asked.Id.Trim())).Select(asked => asked.Id.Trim()).ToList();
            if (unknown.Count > 0)
            {
                throw new ArgumentException("No feed of this podcast lists " + string.Join(", ", unknown) + ".", nameof(entries));
            }

            var (retry, skip) = Misses(sub);
            var plan = Plan(podcast, sub, sources, LocalFiles(podcast), PodcastBackfill.None, retry, skip, 0);
            var held = plan.Decision.Held;
            var here = entries.Select(asked => byId[asked.Id.Trim()]).Where(held.Contains).Select(entry => entry.Title).ToList();
            if (here.Count > 0)
            {
                throw new ArgumentException("Already here: " + string.Join("; ", here) + ".", nameof(entries));
            }

            if (!keyholder)
            {
                // Only a keyholder asks for what the show's rules keep out; anyone
                // else is refused before anything is written down.
                var keptOut = new HashSet<PodcastFeedEpisode>(plan.Excluded, ReferenceEqualityComparer.Instance);
                var refused = entries.Select(asked => byId[asked.Id.Trim()]).Where(keptOut.Contains).Select(entry => entry.Title).ToList();
                if (refused.Count > 0)
                {
                    throw new ArgumentException(
                        (refused.Count == 1 ? "That episode is" : "Those episodes are") + " kept out by this show's settings: " + string.Join("; ", refused) + ".",
                        nameof(entries));
                }
            }

            var ids = entries.Select(asked => asked.Id.Trim()).ToHashSet(StringComparer.Ordinal);
            var keys = entries.Select(asked => byId[asked.Id.Trim()].Key ?? asked.Id.Trim()).ToHashSet(StringComparer.Ordinal);
            var now = DateTime.UtcNow;
            Upsert(podcast, current =>
            {
                current.Wanted = (current.Wanted ?? Array.Empty<PodcastWantedEntry>())
                    .Where(earlier => earlier.Id is null || !ids.Contains(earlier.Id.Trim()))
                    .Concat(entries.Select(asked => new PodcastWantedEntry { Id = asked.Id.Trim(), Folder = asked.Folder?.Trim(), Name = asked.Name?.Trim() }))
                    .ToArray();

                // Asking again is asking afresh: earlier failures do not count.
                current.Missed = (current.Missed ?? Array.Empty<PodcastFetchMiss>()).Where(miss => !ids.Contains(miss.Id)).ToArray();

                // Who asked, kept after the episode arrives: it stays until they
                // have played it. An API key (a script, an administrator's tool)
                // is nobody in particular; its ask is kept as an empty asker, and
                // the episode stays until anyone has played it. Before 2026-10-09
                // it kept nothing, and on a podcast keeping its newest few an old
                // episode asked for that way went at the next pass, unplayed.
                current.Asks = (current.Asks ?? Array.Empty<PodcastAsk>())
                    .Where(earlier => !(earlier.AskedBy.Equals(askedBy) && earlier.EntryId is not null && keys.Contains(earlier.EntryId.Trim())))
                    .Concat(keys.Select(key => new PodcastAsk { EntryId = key, AskedBy = askedBy, AskedAt = now }))
                    .ToArray();
            });
            _logger.LogInformation("{Podcast}: {Count} episode(s) asked for by name{By}", podcast.Name, ids.Count, askedBy.IsEmpty() ? " with an API key" : " by user " + askedBy.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
            FetchSoon(podcast);
            return await StatusAsync(podcast, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<PodcastFetchStatus> StatusAsync(Podcast podcast, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            var sub = SubscriptionFor(podcast);
            var status = new PodcastFetchStatus
            {
                ItemId = podcast.Id,
                Name = podcast.Name,
                FeedUrl = podcast.FeedUrl,
                Subscribed = sub.Subscribed,
                Backfill = sub.Backfill ?? string.Empty,
                SubscribedAt = sub.SubscribedAt,
                FollowedTo = sub.FollowedTo,
                LastFetchAt = sub.LastFetchAt,
                LastError = sub.LastError,
                Fetching = _inFlight.TryGetValue(podcast.Id, out var running) && !running.IsCompleted,
                Keep = sub.Keep,
                Routes = sub.Routes ?? Array.Empty<PodcastRoute>(),
                Organized = sub.Organized,
                Wanted = sub.Wanted?.Length ?? 0,
                HeldBy = sub.HeldBy ?? Array.Empty<PodcastHeldBy>(),
                Asks = sub.Asks?.Length ?? 0,
                AddedBy = sub.AddedBy,
                CanChangeAddedBy = true,
                Cadence = sub.Cadence,
            };

            var sources = await LoadAsync(podcast, sub, cancellationToken).ConfigureAwait(false);
            if (sources is null)
            {
                return status;
            }

            status.Feeds = sources.Feeds.Select(feed => new PodcastFeedSummary
            {
                Label = feed.Source.Label,
                Host = Uri.TryCreate(feed.Source.Url, UriKind.Absolute, out var address) ? address.Host : string.Empty,
                AddedAt = feed.Source.AddedAt,
                Readable = feed.Feed is not null,
                InFeed = feed.Feed?.Episodes.Count ?? 0,
            }).ToArray();
            if (sources.Feeds.All(feed => feed.Feed is null) || string.IsNullOrWhiteSpace(podcast.Path))
            {
                return status;
            }

            PodcastBackfill.TryParse(sub.Backfill, out var order);
            var (retry, skip) = Misses(sub);
            var plan = Plan(podcast, sub, sources, LocalFiles(podcast), order, retry, skip, int.MaxValue);
            var decision = plan.Decision;
            status.InFeed = sources.Entries.Count;
            status.OnDisk = decision.Present;
            status.Pending = decision.Entries.Count;
            status.Excluded = plan.Excluded.Count;
            status.Missed = retry.Count;
            status.GivenUp = skip.Count;
            return status;
        }

        /// <inheritdoc />
        /// <remarks>
        /// A request that arrives while a fetch of the same podcast is running
        /// is not lost: that fetch planned its pass before the request came, so
        /// it goes round once more when it is done. Two episodes asked for a
        /// moment apart (rehearsal, 2026-10-06) otherwise left the second
        /// waiting for the next scheduled pass, hours later.
        /// </remarks>
        public void FetchSoon(Podcast podcast, bool retryGivenUp = false)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            if (retryGivenUp && SubscriptionFor(podcast).Missed is { Length: > 0 })
            {
                Upsert(podcast, ResetMisses);
            }

            lock (_inFlightLock)
            {
                if (_inFlight.TryGetValue(podcast.Id, out var running) && !running.IsCompleted)
                {
                    _again[podcast.Id] = true;
                    return;
                }

                // Stored before it can finish: its own clearing away waits for this lock.
                _inFlight[podcast.Id] = Task.Run(() => RunPassesAsync(podcast));
            }
        }

        /// <inheritdoc />
        public async Task FetchAsync(Podcast podcast, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);

            if (string.IsNullOrWhiteSpace(podcast.FeedUrl) || string.IsNullOrWhiteSpace(podcast.Path))
            {
                return;
            }

            var gate = _gates.GetOrAdd(podcast.Id, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_removed.ContainsKey(podcast.Id))
                {
                    // Gone from the library, so this pass was queued before the show was removed. A show added again
                    // in the same folder has the same id, and once it is back it is fetched as any other.
                    if (_libraryManager.GetItemById<Podcast>(podcast.Id) is null)
                    {
                        return;
                    }

                    _removed.TryRemove(podcast.Id, out _);
                }

                await FetchLockedAsync(podcast, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }

        /// <inheritdoc />
        public async Task FetchAllAsync(IProgress<double> progress, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);

            var podcasts = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Podcast],
                Recursive = true,
            }).OfType<Podcast>().Where(podcast => !string.IsNullOrWhiteSpace(podcast.FeedUrl)).ToList();

            var done = 0;
            foreach (var podcast in podcasts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await FetchAsync(podcast, cancellationToken).ConfigureAwait(false);
                done++;
                progress.Report(100.0 * done / podcasts.Count);
            }

            progress.Report(100);
        }

        /// <summary>
        /// The pass a podcast is running, if any, for tests.
        /// </summary>
        /// <param name="podcastId">The podcast's id.</param>
        /// <returns>The pass's task, or null when none is recorded.</returns>
        internal Task? InFlight(Guid podcastId)
        {
            return _inFlight.TryGetValue(podcastId, out var running) ? running : null;
        }

        /// <summary>
        /// Passes over one podcast, again for as long as requests keep landing while one runs.
        /// </summary>
        /// <param name="podcast">The podcast.</param>
        /// <returns>A task that completes when no request is left.</returns>
        private async Task RunPassesAsync(Podcast podcast)
        {
            var id = podcast.Id;
            try
            {
                do
                {
                    _again.TryRemove(id, out _);
                    await FetchAsync(podcast, CancellationToken.None).ConfigureAwait(false);
                }
                while (_again.ContainsKey(id));
            }
            catch (Exception ex)
            {
                // Nothing awaits this; an error here is logged or lost.
                _logger.LogError(ex, "Fetching {Podcast} failed", podcast.Name);
            }
            finally
            {
                bool again;
                lock (_inFlightLock)
                {
                    _inFlight.TryRemove(id, out _);

                    // A request that landed between the last look and here.
                    again = _again.TryRemove(id, out _);
                }

                if (again)
                {
                    FetchSoon(podcast);
                }
            }
        }

        private static void WriteNfo(string folderPath, string title, string feedUrl)
        {
            var path = Path.Combine(folderPath, NfoFileName);
            if (File.Exists(path))
            {
                return;
            }

            var document = new XDocument(
                new XDeclaration("1.0", "utf-8", "yes"),
                new XElement(
                    "podcast",
                    new XElement("title", title),
                    new XElement("uniqueid", new XAttribute("type", Podcast.FeedProviderId), new XAttribute("default", "true"), feedUrl)));
            document.Save(path);
        }

        private static bool SameFeed(string? a, string? b)
        {
            return string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private async Task FetchLockedAsync(Podcast podcast, CancellationToken cancellationToken)
        {
            var sub = SubscriptionFor(podcast);
            PodcastBackfill.TryParse(sub.Backfill, out var order);
            var downloads = sub.Subscribed || order.Kind != PodcastBackfillKind.None || sub.Wanted is { Length: > 0 };

            var sources = await LoadAsync(podcast, sub, cancellationToken).ConfigureAwait(false);
            if (sources is null || sources.Feeds.All(feed => feed.Feed is null))
            {
                if (downloads)
                {
                    Record(podcast, sources is { Feeds.Count: > 1 } ? "None of the feeds could be read." : "The feed could not be read.", clearBackfill: false, fetchedIds: null);
                }

                return;
            }

            RecordCadence(podcast, sources);
            if (downloads)
            {
                await DownloadDueAsync(podcast, sub, order, sources, cancellationToken).ConfigureAwait(false);
            }

            // For every podcast with a feed, followed or not: show notes, a
            // transcript or a chapter list are part of an episode already here,
            // not a new download. The podcast's own description is its own
            // feed's, never a donor feed's thank-you note.
            var entries = EntriesById(sources.Entries);
            var own = sources.Feeds.FirstOrDefault(feed => SameFeed(feed.Source.Url, podcast.FeedUrl)).Feed;
            await RefreshShowNotesAsync(podcast, own, entries, cancellationToken).ConfigureAwait(false);
            await FetchExtrasAsync(podcast, entries, cancellationToken).ConfigureAwait(false);
            ApplyKeep(podcast, sources);
        }

        /// <summary>
        /// Keeps how often the show puts out episodes on its order, as its feeds say now.
        /// </summary>
        /// <remarks>
        /// Only from a look that read every one of the show's feeds: from one feed of two, a show would look quieter than it
        /// is. Written only when the numbers change, so a look that finds nothing new writes nothing, and only onto an order
        /// the show already has: working this out places no order for a show nobody added.
        /// </remarks>
        private void RecordCadence(Podcast podcast, PodcastSources sources)
        {
            if (!sources.AllRead)
            {
                return;
            }

            var cadence = PodcastCadences.Of(sources.Entries, Time.GetUtcNow().UtcDateTime);
            lock (_configLock)
            {
                var configuration = Configuration;
                var sub = Stored(configuration, podcast);
                if (sub is null || PodcastCadences.Same(sub.Cadence, cadence))
                {
                    return;
                }

                sub.Cadence = cadence;
                _configurationManager.SaveConfiguration(PodcastFetchConfigurationStore.Key, configuration);
            }
        }

        /// <summary>
        /// Keeps show notes as the feed has them now.
        /// </summary>
        /// <remarks>
        /// An episode's notes are read once, when it is matched; a feed that
        /// corrects them, or a server that learns to keep their links, would
        /// otherwise never reach an episode already here. Cheap enough to do
        /// every pass: a comparison per episode, a write only where they differ.
        /// Notes somebody locked are theirs.
        /// </remarks>
        private async Task RefreshShowNotesAsync(Podcast podcast, PodcastFeed? feed, Dictionary<string, PodcastFeedEpisode> entries, CancellationToken cancellationToken)
        {
            var updated = 0;
            if (feed is not null
                && !podcast.IsLocked
                && !podcast.LockedFields.Contains(MetadataField.Overview)
                && !string.IsNullOrWhiteSpace(feed.Description)
                && !string.Equals(podcast.Overview, feed.Description, StringComparison.Ordinal))
            {
                podcast.Overview = feed.Description;
                await _libraryManager.UpdateItemAsync(podcast, podcast.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                updated++;
            }

            foreach (var episode in podcast.GetRecursiveChildren(item => item is PodcastEpisode).OfType<PodcastEpisode>())
            {
                var id = episode.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey);
                if (string.IsNullOrWhiteSpace(id)
                    || !entries.TryGetValue(id.Trim(), out var entry)
                    || string.IsNullOrWhiteSpace(entry.Description)
                    || episode.IsLocked
                    || episode.LockedFields.Contains(MetadataField.Overview)
                    || string.Equals(episode.Overview, entry.Description, StringComparison.Ordinal))
                {
                    continue;
                }

                episode.Overview = entry.Description;
                await _libraryManager.UpdateItemAsync(episode, podcast, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                updated++;
            }

            if (updated > 0)
            {
                _logger.LogInformation("{Podcast}: show notes brought up to date on {Count} item(s)", podcast.Name, updated);
            }
        }

        private static Dictionary<string, PodcastFeedEpisode> EntriesById(IEnumerable<PodcastFeedEpisode> listed)
        {
            var entries = new Dictionary<string, PodcastFeedEpisode>(StringComparer.Ordinal);
            foreach (var entry in listed)
            {
                foreach (var id in new[] { entry.Guid, entry.EnclosureUrl })
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        entries.TryAdd(id.Trim(), entry);
                    }
                }
            }

            return entries;
        }

        private async Task DownloadDueAsync(Podcast podcast, PodcastSubscription sub, PodcastBackfill order, PodcastSources sources, CancellationToken cancellationToken)
        {
            var configuration = Configuration;
            var local = LocalFiles(podcast);
            var (retry, skip) = Misses(sub);

            // The same reckoning the preview shows: what is fetched, how it is
            // named and where each file goes are decided before any download
            // starts, so the numbers a route gives follow the order the entries
            // came out, not the order the downloads happen to finish in.
            var plan = Plan(podcast, sub, sources, local, order, retry, skip, configuration.MostPerPass);
            var decision = plan.Decision;
            var unread = UnreadSentence(sources);
            if (decision.Entries.Count == 0)
            {
                _logger.LogDebug("{Podcast}: nothing to fetch. {Reason}", podcast.Name, decision.Reason);
                Record(podcast, Join(skip.Count == 0 ? null : GivenUpSentence(skip.Count), unread), clearBackfill: order.Kind != PodcastBackfillKind.None && decision.Present > 0, fetchedIds: null, newestHeld: decision.NewestHeld);
                if (sub.Wanted is { Length: > 0 })
                {
                    Upsert(podcast, current => current.Wanted = Settle(current.Wanted, plan, Array.Empty<string>(), Array.Empty<string>()));
                }

                return;
            }

            var style = plan.Style;
            _logger.LogInformation("{Podcast}: fetching {Count} episode(s) into {Folder} ({Style} names)", podcast.Name, decision.Entries.Count, podcast.Path, style);

            var places = plan.Places;
            foreach (var (entry, place) in places)
            {
                if (!Directory.Exists(place.Folder))
                {
                    Directory.CreateDirectory(place.Folder);
                    GiveFolderItsParentsOwner(place.Folder, podcast.Path);
                }

                _logger.LogInformation("{Podcast}: {Title} is filed in {Folder} as {Stem}", podcast.Name, entry.Title, Path.GetRelativePath(podcast.Path, place.Folder), place.Stem ?? "(the folder's own naming)");
            }

            // Every name the folder already uses, so no entry is written over
            // another entry's file; names this pass gives are added as it goes.
            var taken = new HashSet<string>(local.Select(file => file.Stem), StringComparer.OrdinalIgnoreCase);
            var takenLock = new object();
            var fetched = new ConcurrentBag<(PodcastFeedEpisode Entry, string Path, string? Shown)>();
            var failed = new ConcurrentBag<(PodcastFeedEpisode Entry, string Error, bool Gone)>();
            using var lanes = new SemaphoreSlim(Math.Max(1, configuration.DownloadsAtOnce));
            await Task.WhenAll(decision.Entries.Select(async entry =>
            {
                await lanes.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    HashSet<string> takenNow;
                    lock (takenLock)
                    {
                        takenNow = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
                    }

                    places.TryGetValue(entry, out var place);
                    var result = await _downloader.FetchAsync(entry, place?.Folder ?? podcast.Path, style, takenNow, place?.Stem, cancellationToken).ConfigureAwait(false);
                    if (result.Path is null)
                    {
                        failed.Add((entry, result.Error ?? "It could not be fetched.", result.Gone));
                    }
                    else
                    {
                        lock (takenLock)
                        {
                            taken.Add(Path.GetFileNameWithoutExtension(result.Path));
                        }

                        fetched.Add((entry, result.Path, place?.ShownName));
                    }
                }
                finally
                {
                    lanes.Release();
                }
            })).ConfigureAwait(false);

            if (!fetched.IsEmpty)
            {
                await TakeInAsync(podcast, cancellationToken).ConfigureAwait(false);
                await StampAsync(podcast, fetched, cancellationToken).ConfigureAwait(false);
            }

            var finished = order.Kind != PodcastBackfillKind.None && failed.IsEmpty && decision.Entries.Count < configuration.MostPerPass;
            var givenUpNow = 0;
            Upsert(podcast, current =>
            {
                current.LastFetchAt = DateTime.UtcNow;
                if (finished)
                {
                    current.Backfill = string.Empty;
                }

                // How far the folder has been followed: what it held, and what this
                // pass brought, so an episode deleted before the next pass stays gone.
                current.FollowedTo = PodcastFetchPlan.Advance(current.FollowedTo, decision.NewestHeld, fetched.Select(hit => hit.Entry.PublishedAt), current.LastFetchAt.Value);

                var fetchedIds = fetched.Select(hit => hit.Entry.Key).Where(id => id is not null).Select(id => id!).ToList();
                current.Fetched = (current.Fetched ?? Array.Empty<string>()).Concat(fetchedIds).Distinct(StringComparer.Ordinal).ToArray();

                var misses = (current.Missed ?? Array.Empty<PodcastFetchMiss>()).Where(miss => !fetchedIds.Contains(miss.Id, StringComparer.Ordinal)).ToList();
                foreach (var (entry, error, gone) in failed)
                {
                    if (entry.Key is not { } id)
                    {
                        continue;
                    }

                    var miss = misses.FirstOrDefault(known => string.Equals(known.Id, id, StringComparison.Ordinal));
                    if (miss is null)
                    {
                        miss = new PodcastFetchMiss { Id = id, FirstMissedAt = DateTime.UtcNow };
                        misses.Add(miss);
                    }

                    miss.Attempts++;
                    miss.LastMissedAt = DateTime.UtcNow;
                    miss.Error = error;
                    if (!miss.GivenUp && miss.Attempts >= (gone ? GoneAttemptsBeforeGivingUp : AttemptsBeforeGivingUp))
                    {
                        miss.GivenUp = true;
                        givenUpNow++;
                        _logger.LogWarning("{Podcast}: giving up on {Title} after {Attempts} attempt(s): {Error}", podcast.Name, entry.Title, miss.Attempts, error);
                    }
                }

                current.Missed = misses.ToArray();
                var givenUp = misses.Count(miss => miss.GivenUp);
                current.LastError = Join(
                    failed.IsEmpty
                        ? (givenUp > 0 ? GivenUpSentence(givenUp) : null)
                        : FailureSentence(failed.Count, decision.Entries.Count, givenUp, failed.First().Error),
                    unread);
                current.Wanted = Settle(
                    current.Wanted,
                    plan,
                    fetchedIds,
                    misses.Where(miss => miss.GivenUp).Select(miss => miss.Id).ToList());
            });
            _logger.LogInformation("{Podcast}: fetched {Fetched}, failed {Failed}, given up on {GivenUp}", podcast.Name, fetched.Count, failed.Count, givenUpNow);
            Announce(podcast, sub, decision, fetched);
        }

        /// <summary>
        /// Tells the listeners who asked about this show of the new episodes this pass brought.
        /// </summary>
        /// <remarks>
        /// Only what following the feed brought, released in the last two weeks
        /// (<see cref="PodcastPushPlan.Announceable"/>), and only once the library
        /// holds it, so the notification opens an episode that is there. A failure
        /// here is logged and never fails the pass: the episodes are in already.
        /// The sending is started and not waited for: the show's lock is held until
        /// the pass returns, and Apple being slow must not hold up a listener's Get
        /// or the owner's Remove (review 2026-10-29). The sending caps itself.
        /// </remarks>
        private void Announce(Podcast podcast, PodcastSubscription sub, PodcastFetchDecision decision, IEnumerable<(PodcastFeedEpisode Entry, string Path, string? Shown)> fetched)
        {
            var paths = new Dictionary<PodcastFeedEpisode, string>(ReferenceEqualityComparer.Instance);
            foreach (var (entry, path, _) in fetched)
            {
                paths.TryAdd(entry, path);
            }

            var announce = PodcastPushPlan.Announceable(paths.Keys, decision.New, HeldByIds(sub)?.Keys, DateTime.UtcNow);
            if (announce.Count == 0)
            {
                return;
            }

            var episodes = new List<PodcastNewEpisode>(announce.Count);
            foreach (var entry in announce)
            {
                if (_libraryManager.FindByPath(paths[entry], false) is PodcastEpisode episode)
                {
                    episodes.Add(new PodcastNewEpisode(episode.Id, string.IsNullOrWhiteSpace(episode.Name) ? entry.Title : episode.Name, entry.PublishedAt!.Value));
                }
            }

            if (episodes.Count == 0)
            {
                _logger.LogInformation("{Podcast}: {Count} new episode(s), none in the library yet to tell anybody about", podcast.Name, announce.Count);
                return;
            }

            Task sending;
            try
            {
                sending = _push.AnnounceAsync(podcast, episodes, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{Podcast}: telling listeners about new episodes failed", podcast.Name);
                return;
            }

            var name = podcast.Name;
            _ = sending.ContinueWith(
                done => _logger.LogWarning(done.Exception, "{Podcast}: telling listeners about new episodes failed", name),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Gives each episode this pass fetched the feed entry it was fetched as, where the scan could not tell.
        /// </summary>
        /// <remarks>
        /// The scan names an episode's entry by its title, and refuses when two
        /// entries share one ("Trailer"). The fetcher knows which entry it
        /// downloaded, so it says: id, title, date and numbers, the same facts
        /// the feed provider would give. Without this the file counted as held by
        /// nothing, and the next pass fetched the entry again under another name.
        /// </remarks>
        private async Task StampAsync(Podcast podcast, IEnumerable<(PodcastFeedEpisode Entry, string Path, string? Shown)> fetched, CancellationToken cancellationToken)
        {
            var stamped = 0;
            var named = 0;
            foreach (var (entry, path, shown) in fetched)
            {
                if (entry.Key is not { } id || _libraryManager.FindByPath(path, false) is not PodcastEpisode episode || episode.IsLocked)
                {
                    continue;
                }

                // The fetcher knows which entry it downloaded; a scan that
                // matched the file by title can only have guessed, and a guess
                // can be another entry's ("Chapter 38 - Welcome to the Triad"
                // filed in Shift Notes is not the chapter itself). So what was
                // fetched is what the file is, whatever the scan said.
                var changed = false;
                var known = episode.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey);
                if (!string.Equals(known, id, StringComparison.Ordinal))
                {
                    var wrong = !string.IsNullOrEmpty(known);
                    if (wrong)
                    {
                        _logger.LogInformation("{Podcast}: {File} was matched to another entry by its title; it is {Title}, as fetched", podcast.Name, Path.GetFileName(path), entry.Title);
                    }

                    // What the wrong match wrote (its number, date and notes) is
                    // nothing to fall back on: only the file's own name is.
                    var built = PodcastEpisodeFeedProvider.Build(entry, wrong ? new SongInfo { Name = Path.GetFileNameWithoutExtension(path) } : episode.GetLookupInfo());
                    episode.Name = built.Name;
                    episode.IndexNumber = built.IndexNumber;
                    episode.ParentIndexNumber = built.ParentIndexNumber;
                    episode.PremiereDate = built.PremiereDate;
                    episode.ProductionYear = built.ProductionYear;
                    if (!string.IsNullOrWhiteSpace(built.Overview))
                    {
                        episode.Overview = built.Overview;
                    }
                    else if (wrong)
                    {
                        episode.Overview = null;
                    }

                    episode.SetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey, id);
                    changed = true;
                    stamped++;
                }

                // A route's name, shown in place of the feed's to match a folder
                // somebody named by hand, and locked: the feed provider would put
                // the feed's title back on the next refresh.
                if (shown is not null
                    && (!string.Equals(episode.Name, shown, StringComparison.Ordinal) || !episode.LockedFields.Contains(MetadataField.Name)))
                {
                    episode.Name = shown;
                    if (!episode.LockedFields.Contains(MetadataField.Name))
                    {
                        episode.LockedFields = episode.LockedFields.Append(MetadataField.Name).ToArray();
                    }

                    changed = true;
                    named++;
                }

                if (changed)
                {
                    await _libraryManager.UpdateItemAsync(episode, podcast, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                }
            }

            if (stamped > 0)
            {
                _logger.LogInformation("{Podcast}: {Count} fetched episode(s) given their feed entry by the fetcher, the scan having matched them to none", podcast.Name, stamped);
            }

            if (named > 0)
            {
                _logger.LogInformation("{Podcast}: {Count} fetched episode(s) shown under the names their route gave them", podcast.Name, named);
            }
        }

        private IReadOnlyCollection<string> StemsIn(string folder)
        {
            if (!Directory.Exists(folder))
            {
                return Array.Empty<string>();
            }

            return Directory.EnumerateFiles(folder)
                .Where(file => !Path.GetFileName(file).StartsWith('.', StringComparison.Ordinal) && _namingOptions.AudioFileExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                .Select(file => Path.GetFileNameWithoutExtension(file))
                .ToList();
        }

        private static string FailureSentence(int failed, int chosen, int givenUp, string firstError)
        {
            var sentence = FormattableString.Invariant($"{failed} of {chosen} could not be fetched ({firstError.TrimEnd('.')}); ");
            return givenUp > 0
                ? sentence + FormattableString.Invariant($"{givenUp} given up on after repeated failures. Fetching by hand tries them again.")
                : sentence + "they will be tried again.";
        }

        private static string GivenUpSentence(int givenUp)
        {
            return FormattableString.Invariant($"{givenUp} episode(s) given up on after repeated failures. Fetching by hand tries them again.");
        }

        private static (HashSet<string> Retry, HashSet<string> Skip) Misses(PodcastSubscription sub)
        {
            var retry = new HashSet<string>(StringComparer.Ordinal);
            var skip = new HashSet<string>(StringComparer.Ordinal);
            foreach (var miss in sub.Missed ?? Array.Empty<PodcastFetchMiss>())
            {
                if (string.IsNullOrWhiteSpace(miss.Id))
                {
                    continue;
                }

                (miss.GivenUp ? skip : retry).Add(miss.Id.Trim());
            }

            return (retry, skip);
        }

        private static void ResetMisses(PodcastSubscription sub)
        {
            foreach (var miss in sub.Missed ?? Array.Empty<PodcastFetchMiss>())
            {
                miss.GivenUp = false;
                miss.Attempts = 0;
            }
        }

        /// <summary>
        /// Stores the transcripts and chapters the feed offers for episodes that have none yet.
        /// </summary>
        /// <remarks>
        /// A transcript becomes the episode's lyrics, kept in the server's own
        /// metadata folder rather than beside the audio, and a refresh is queued so
        /// the episode starts offering it. Chapters are stored as the episode's
        /// chapters; a client uses them where the file itself carries none.
        /// Chapters and transcripts inside the file are never replaced.
        /// </remarks>
        private async Task FetchExtrasAsync(Podcast podcast, Dictionary<string, PodcastFeedEpisode> entries, CancellationToken cancellationToken)
        {
            var language = podcast.GetPreferredMetadataLanguage();
            var tried = 0;
            var transcripts = 0;
            var chapters = 0;
            foreach (var episode in podcast.GetRecursiveChildren(item => item is PodcastEpisode).OfType<PodcastEpisode>())
            {
                if (tried >= MostExtrasPerPass)
                {
                    break;
                }

                var id = episode.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey);
                if (string.IsNullOrWhiteSpace(id) || !entries.TryGetValue(id.Trim(), out var entry))
                {
                    continue;
                }

                var wantsChapters = (entry.InlineChapters.Count > 0 || !string.IsNullOrWhiteSpace(entry.ChaptersUrl))
                    && !RecentlyFailed(episode, "chapters")
                    && _chapterManager.GetChapters(episode.Id).Count == 0;
                var wantsTranscript = entry.Transcripts.Count > 0
                    && !RecentlyFailed(episode, "transcript")
                    && episode.LyricFiles is not { Count: > 0 }
                    && !episode.GetMediaStreams().Any(stream => stream.Type == MediaStreamType.Lyric);
                if (!wantsChapters && !wantsTranscript)
                {
                    continue;
                }

                tried++;
                if (wantsChapters)
                {
                    if (await SaveChaptersAsync(episode, entry, cancellationToken).ConfigureAwait(false))
                    {
                        chapters++;
                    }
                    else
                    {
                        _extrasFailed[FailureKey(episode, "chapters")] = DateTime.UtcNow;
                    }
                }

                if (wantsTranscript)
                {
                    if (await SaveTranscriptAsync(episode, entry, language, cancellationToken).ConfigureAwait(false))
                    {
                        transcripts++;
                    }
                    else
                    {
                        _extrasFailed[FailureKey(episode, "transcript")] = DateTime.UtcNow;
                    }
                }
            }

            if (transcripts > 0 || chapters > 0)
            {
                _logger.LogInformation("{Podcast}: stored {Transcripts} transcript(s) and chapters for {Chapters} episode(s)", podcast.Name, transcripts, chapters);
            }
        }

        private async Task<bool> SaveChaptersAsync(PodcastEpisode episode, PodcastFeedEpisode entry, CancellationToken cancellationToken)
        {
            var found = entry.InlineChapters.Count > 0
                ? entry.InlineChapters
                : PodcastChapters.ParseJson(await _feeds.GetTextAsync(entry.ChaptersUrl, cancellationToken).ConfigureAwait(false));

            var runtime = episode.RunTimeTicks is > 0 ? TimeSpan.FromTicks(episode.RunTimeTicks.Value) : (TimeSpan?)null;
            var usable = found.Where(chapter => runtime is null || chapter.Start < runtime).ToList();

            // One chapter at the start is not a table of contents.
            if (usable.Count < 2)
            {
                return false;
            }

            _chapterManager.SaveChapters(
                episode,
                usable.Select(chapter => new ChapterInfo { StartPositionTicks = chapter.Start.Ticks, Name = chapter.Title }).ToList());
            return true;
        }

        private async Task<bool> SaveTranscriptAsync(PodcastEpisode episode, PodcastFeedEpisode entry, string language, CancellationToken cancellationToken)
        {
            var link = PodcastTranscripts.Choose(entry.Transcripts, language);
            if (link is null)
            {
                return false;
            }

            var content = await _feeds.GetTextAsync(link.Url, cancellationToken).ConfigureAwait(false);
            var converted = PodcastTranscripts.Convert(content, link.Type, link.Url);
            if (converted is null)
            {
                return false;
            }

            var saved = await _lyricManager.SaveLyricAsync(episode, converted.Value.Format, converted.Value.Text).ConfigureAwait(false);
            if (saved is null)
            {
                _logger.LogWarning("{Episode}: the transcript from {Url} could not be stored as lyrics", episode.Name, link.Url);
                return false;
            }

            // The probe is what turns a lyric file into the episode's lyric
            // stream; it runs again because the lyric files it knows have changed.
            _providerManager.QueueRefresh(episode.Id, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), RefreshPriority.Low);
            return true;
        }

        /// <summary>
        /// Removes the episodes a podcast no longer keeps, and forgets requests nobody is waiting on.
        /// </summary>
        /// <remarks>
        /// Only episodes the fetcher downloaded go, and only those whose entries
        /// are not among the newest the podcast keeps (<see cref="PodcastKeep"/>,
        /// the reckoning the fetch makes too). Files somebody put in the folder are
        /// never touched, whatever their age; neither is an episode any listener is
        /// partway through, nor one somebody asked for and has not played to the
        /// end: each goes at a later pass, once they are done. Nothing is removed
        /// or forgotten while any feed could not be read, because an entry missing
        /// from a feed that did not answer is not an entry that left it.
        /// </remarks>
        private void ApplyKeep(Podcast podcast, PodcastSources sources)
        {
            var sub = SubscriptionFor(podcast);
            if (sub.Asks is not { Length: > 0 } && (sub.Keep <= 0 || sub.Fetched is not { Length: > 0 }))
            {
                return;
            }

            if (!sources.AllRead)
            {
                _logger.LogDebug("{Podcast}: not every feed could be read; nothing is removed or forgotten this time", podcast.Name);
                return;
            }

            // Read from the database, not the podcast's cached children: a child
            // carries the listeners' play state as it was when the folder was
            // read, and the user data manager answers from that copy. Marked
            // played after the episode arrived, it still read unplayed, and the
            // episode was kept for ever (rehearsal, 2026-10-09); a place reached
            // since the read would read as none, and the episode would go.
            var episodes = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = [BaseItemKind.PodcastEpisode],
                    AncestorIds = [podcast.Id],
                    Recursive = true,
                    DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(true),
                })
                .OfType<PodcastEpisode>()
                .Select(episode => (Episode: episode, EntryId: (string?)episode.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey)))
                .ToList();
            var users = _userManager.GetUsers().ToList();
            var asks = sub.Asks ?? Array.Empty<PodcastAsk>();
            var (remove, kept) = PodcastKeep.Pass(
                sources,
                sub.Keep,
                sub.Routes ?? Array.Empty<PodcastRoute>(),
                sub.Fetched ?? Array.Empty<string>(),
                asks,
                episodes,
                episode => users.Any(user => _userDataManager.GetUserData(user, episode) is { PlaybackPositionTicks: > 0, Played: false }),
                (userId, episode) => _userManager.GetUserById(userId) is not { } user || _userDataManager.GetUserData(user, episode) is { Played: true },
                episode => users.Any(user => _userDataManager.GetUserData(user, episode) is { Played: true }));

            if (kept.Length != asks.Length)
            {
                var forgotten = asks.Except(kept).Select(ask => (ask.EntryId, ask.AskedBy, ask.AskedAt)).ToHashSet();
                Upsert(podcast, current => current.Asks = (current.Asks ?? Array.Empty<PodcastAsk>())
                    .Where(ask => !forgotten.Contains((ask.EntryId, ask.AskedBy, ask.AskedAt)))
                    .ToArray());
                _logger.LogInformation("{Podcast}: forgot {Count} request(s): played to the end by everyone who asked, or on no feed any more", podcast.Name, forgotten.Count);
            }

            foreach (var episode in remove)
            {
                _logger.LogInformation("{Podcast}: removing {Episode} ({Path}), not among the newest {Keep} kept", podcast.Name, episode.Name, episode.Path, sub.Keep);
                _libraryManager.DeleteItem(episode, new DeleteOptions { DeleteFileLocation = true }, true);
            }

            if (remove.Count > 0)
            {
                _logger.LogInformation("{Podcast}: removed {Removed} episode(s) past the newest {Keep}", podcast.Name, remove.Count, sub.Keep);
            }
        }

        private static string FailureKey(BaseItem episode, string what)
        {
            return episode.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + "/" + what;
        }

        private static bool RecentlyFailed(BaseItem episode, string what)
        {
            return _extrasFailed.TryGetValue(FailureKey(episode, what), out var when) && DateTime.UtcNow - when < _extrasRetry;
        }

        /// <summary>
        /// Reads the podcast's folder again so what was just fetched is in the library now.
        /// </summary>
        /// <remarks>
        /// Done here rather than left to the library monitor: the monitor's refresh
        /// queues behind whatever else the server is refreshing, which on a scan
        /// is thousands of items, and a request somebody is watching should show
        /// its first episode within seconds of the download. The monitor is told
        /// as well, for anything the direct read missed.
        /// </remarks>
        private async Task TakeInAsync(Podcast podcast, CancellationToken cancellationToken)
        {
            var reading = _reading.GetOrAdd(podcast.Id, _ => new SemaphoreSlim(1, 1));
            await reading.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await podcast.ValidateChildren(
                    new Progress<double>(),
                    new MetadataRefreshOptions(new DirectoryService(_fileSystem)),
                    recursive: true,
                    allowRemoveRoot: false,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The files are on disk and the next scan finds them; a failed
                // early read is a delay, not a loss.
                _logger.LogWarning(ex, "{Podcast}: the folder could not be re-read after fetching", podcast.Name);
            }
            finally
            {
                reading.Release();
            }

            _libraryMonitor.ReportFileSystemChanged(podcast.Path);
        }

        /// <summary>
        /// A new podcast's first full read, its feed's name, picture and episodes, taking its turn with the read after a fetch.
        /// </summary>
        /// <param name="podcast">The podcast just added.</param>
        /// <returns>A task that completes when the read is done or has failed.</returns>
        private async Task ReadNewPodcastAsync(Podcast podcast)
        {
            var reading = _reading.GetOrAdd(podcast.Id, _ => new SemaphoreSlim(1, 1));
            await reading.WaitAsync().ConfigureAwait(false);
            try
            {
                await _providerManager.RefreshFullItem(
                    podcast,
                    new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                    {
                        MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                        ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The next scan reads it; a failed first read is a delay.
                _logger.LogWarning(ex, "{Podcast}: could not be read when it was added", podcast.Name);
            }
            finally
            {
                reading.Release();
            }
        }

        private void Record(Podcast podcast, string? error, bool clearBackfill, IEnumerable<string>? fetchedIds, DateTime? newestHeld = null)
        {
            Upsert(podcast, sub =>
            {
                sub.LastFetchAt = DateTime.UtcNow;
                sub.LastError = error;
                sub.FollowedTo = PodcastFetchPlan.Advance(sub.FollowedTo, newestHeld, null, sub.LastFetchAt.Value);
                if (clearBackfill)
                {
                    sub.Backfill = string.Empty;
                }

                if (fetchedIds is not null)
                {
                    sub.Fetched = (sub.Fetched ?? Array.Empty<string>()).Concat(fetchedIds).Distinct(StringComparer.Ordinal).ToArray();
                }
            });
        }

        private PodcastSubscription SubscriptionFor(Podcast podcast)
        {
            var configuration = Configuration;
            var stored = Stored(configuration, podcast);
            return stored ?? new PodcastSubscription
            {
                FeedUrl = podcast.FeedUrl,
                ItemId = podcast.Id,
                Subscribed = configuration.FollowIdentifiedPodcasts,
                Backfill = string.Empty,
            };
        }

        /// <summary>
        /// The order stored for a podcast: by its feed, or failing that by the item the order was last seen on.
        /// </summary>
        /// <remarks>
        /// By the item as well, so a podcast re-identified to another feed (a show
        /// that moved hosts, a wrong match put right) keeps its pause, its keep
        /// count and its back-catalogue order rather than silently reverting to
        /// the defaults. Item ids on this server are hashes of the folder's path,
        /// so a library rebuild keeps them too.
        /// </remarks>
        private static PodcastSubscription? Stored(PodcastFetchConfiguration configuration, Podcast podcast)
        {
            return configuration.Subscriptions.FirstOrDefault(sub => SameFeed(sub.FeedUrl, podcast.FeedUrl))
                ?? configuration.Subscriptions.FirstOrDefault(sub => !podcast.Id.Equals(Guid.Empty) && sub.ItemId.Equals(podcast.Id));
        }

        /// <summary>
        /// Places the order for a show somebody has just added: the one place such an order is made, by a single add
        /// or an import alike. It is followed from now, nothing published before now counts as new however old an
        /// episode it starts with, and it says who added it.
        /// </summary>
        /// <remarks>
        /// When the show already has an order (one the library made for a folder it identified, or one stored under
        /// another spelling of the feed), that order is followed again, as a keyholder's add of a show already here
        /// follows it again, and keeps its own beginning: when it was first followed, no floor if it had none, and its
        /// adder as it was.
        /// </remarks>
        /// <param name="podcast">The show.</param>
        /// <param name="addedBy">Who added it, or null.</param>
        /// <param name="details">The rest of the order: what to fetch first, routes.</param>
        private void CreateOrder(Podcast podcast, Guid? addedBy, Action<PodcastSubscription> details)
        {
            lock (_configLock)
            {
                var configuration = Configuration;
                var orders = configuration.Subscriptions.ToList();
                var now = DateTime.UtcNow;
                var sub = Stored(configuration, podcast);
                if (sub is null)
                {
                    sub = SubscriptionFor(podcast);
                    sub.FollowFrom = now;
                    sub.AddedBy = addedBy;
                    orders.Add(sub);
                }
                else if (!SameFeed(sub.FeedUrl, podcast.FeedUrl))
                {
                    _logger.LogInformation("{Podcast}: its order moves from feed {Old} to {New}", podcast.Name, PodcastFeedClient.Describe(sub.FeedUrl), PodcastFeedClient.Describe(podcast.FeedUrl));
                    sub.FeedUrl = podcast.FeedUrl;
                }

                sub.ItemId = podcast.Id;
                sub.Subscribed = true;
                sub.SubscribedAt ??= now;
                details(sub);
                configuration.Subscriptions = orders.ToArray();
                _configurationManager.SaveConfiguration(PodcastFetchConfigurationStore.Key, configuration);
            }
        }

        private void Upsert(Podcast podcast, Action<PodcastSubscription> change)
        {
            lock (_configLock)
            {
                var configuration = Configuration;
                var orders = configuration.Subscriptions.ToList();
                var sub = Stored(configuration, podcast);
                if (sub is null)
                {
                    sub = SubscriptionFor(podcast);
                    orders.Add(sub);
                }
                else if (!SameFeed(sub.FeedUrl, podcast.FeedUrl))
                {
                    _logger.LogInformation("{Podcast}: its order moves from feed {Old} to {New}", podcast.Name, PodcastFeedClient.Describe(sub.FeedUrl), PodcastFeedClient.Describe(podcast.FeedUrl));
                    sub.FeedUrl = podcast.FeedUrl;
                }

                sub.ItemId = podcast.Id;
                change(sub);
                configuration.Subscriptions = orders.ToArray();
                _configurationManager.SaveConfiguration(PodcastFetchConfigurationStore.Key, configuration);
            }
        }

        /// <summary>
        /// The feeds a podcast's episodes come from: its list, or the feed it was identified by.
        /// </summary>
        private static IReadOnlyList<PodcastFeedSource> SourcesFor(Podcast podcast, PodcastSubscription sub)
        {
            if (sub.Feeds is { Length: > 0 } listed)
            {
                return listed;
            }

            return string.IsNullOrWhiteSpace(podcast.FeedUrl)
                ? Array.Empty<PodcastFeedSource>()
                : new[] { new PodcastFeedSource { Url = podcast.FeedUrl } };
        }

        /// <summary>
        /// Every feed of a podcast, read and merged; null when it has none.
        /// </summary>
        private async Task<PodcastSources?> LoadAsync(Podcast podcast, PodcastSubscription sub, CancellationToken cancellationToken)
        {
            var listed = SourcesFor(podcast, sub);
            if (listed.Count == 0)
            {
                return null;
            }

            var read = new List<(PodcastFeedSource Source, PodcastFeed? Feed)>(listed.Count);
            foreach (var source in listed)
            {
                read.Add((source, await _feeds.GetAsync(source.Url, cancellationToken).ConfigureAwait(false)));
            }

            return PodcastSources.Merge(read, podcast.Name);
        }

        private PodcastFetchPlanResult Plan(
            Podcast podcast,
            PodcastSubscription sub,
            PodcastSources sources,
            IReadOnlyList<PodcastLocalFile> local,
            PodcastBackfill order,
            IReadOnlySet<string> retry,
            IReadOnlySet<string> skip,
            int most)
        {
            return PodcastFetchPlanner.Plan(
                sources,
                local,
                podcast.Name,
                podcast.Path,
                order,
                sub.SubscribedAt,
                sub.Subscribed,
                most,
                sub.Keep,
                retry,
                skip,
                sub.Wanted ?? Array.Empty<PodcastWantedEntry>(),
                sub.Routes ?? Array.Empty<PodcastRoute>(),
                StemsIn,
                HeldByIds(sub),
                followFrom: sub.FollowFrom,
                followedTo: sub.FollowedTo,
                overriding: Overriding(sub, sources));
        }

        /// <summary>
        /// The ids asked for that are fetched even where the show's rules keep them out: those a keyholder asked for.
        /// </summary>
        /// <remarks>
        /// A keyholder now, or an API key, which is an administrator's tool and is written down as nobody in particular.
        /// Anyone else's ask follows the rules: one made while a show let its trailers in waits, unfetched, for as long
        /// as the show keeps them out. So does an ask with nobody written down for it at all, which
        /// no ask made since 2026-10-08 is.
        /// </remarks>
        private HashSet<string> Overriding(PodcastSubscription sub, PodcastSources sources)
        {
            var overriding = new HashSet<string>(StringComparer.Ordinal);
            if (sub.Wanted is not { Length: > 0 } wanted)
            {
                return overriding;
            }

            // Asks are written down under the entry's key, as AskForAsync writes them.
            var byId = EntriesById(sources.Entries);
            var asks = sub.Asks ?? Array.Empty<PodcastAsk>();
            foreach (var asked in wanted)
            {
                if (asked?.Id is not { } raw || string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var id = raw.Trim();
                var key = byId.TryGetValue(id, out var entry) && entry.Key is { } known ? known : id;
                if (asks.Any(ask => ask is not null
                    && string.Equals(ask.EntryId?.Trim(), key, StringComparison.Ordinal)
                    && (ask.AskedBy.IsEmpty() || (_userManager.GetUserById(ask.AskedBy) is { } user && user.HasPermission(PermissionKind.IsAdministrator)))))
                {
                    overriding.Add(id);
                }
            }

            return overriding;
        }

        /// <summary>
        /// The order's word on which episode holds which entry, by entry id.
        /// </summary>
        private static Dictionary<string, Guid>? HeldByIds(PodcastSubscription sub)
        {
            if (sub.HeldBy is not { Length: > 0 } said)
            {
                return null;
            }

            var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var held in said)
            {
                if (held is not null && !string.IsNullOrWhiteSpace(held.EntryId) && !held.ItemId.IsEmpty())
                {
                    ids.TryAdd(held.EntryId.Trim(), held.ItemId);
                }
            }

            return ids;
        }

        /// <summary>
        /// A new list of entries held under names of their own, checked: every entry on a feed, every episode in the podcast's folder, no entry twice.
        /// </summary>
        private async Task<PodcastHeldBy[]> CheckHeldByAsync(Podcast podcast, PodcastSubscription current, PodcastHeldBy[] heldBy, CancellationToken cancellationToken)
        {
            if (heldBy.Length == 0)
            {
                return Array.Empty<PodcastHeldBy>();
            }

            if (string.IsNullOrWhiteSpace(podcast.Path))
            {
                throw new ArgumentException("The podcast has no folder for episodes to be in.", nameof(heldBy));
            }

            var sources = await LoadAsync(podcast, current, cancellationToken).ConfigureAwait(false);
            if (sources is null || !sources.AllRead)
            {
                throw new ArgumentException("Every feed of the podcast has to be readable to check which entries episodes hold.", nameof(heldBy));
            }

            var byId = EntriesById(sources.Entries);
            var root = Path.GetFullPath(podcast.Path);
            var checkedList = new List<PodcastHeldBy>(heldBy.Length);
            foreach (var held in heldBy)
            {
                if (held is null || string.IsNullOrWhiteSpace(held.EntryId) || held.ItemId.IsEmpty())
                {
                    throw new ArgumentException("Every held entry needs an entry id and an item id.", nameof(heldBy));
                }

                if (!byId.TryGetValue(held.EntryId.Trim(), out var entry) || entry.Key is not { } key)
                {
                    throw new ArgumentException("No feed of this podcast lists " + held.EntryId.Trim() + ".", nameof(heldBy));
                }

                if (checkedList.Any(known => string.Equals(known.EntryId, key, StringComparison.Ordinal)))
                {
                    throw new ArgumentException("The entry " + key + " is listed twice.", nameof(heldBy));
                }

                if (_libraryManager.GetItemById(held.ItemId) is not PodcastEpisode episode
                    || string.IsNullOrWhiteSpace(episode.Path)
                    || !Path.GetFullPath(episode.Path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new ArgumentException("The item " + held.ItemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + " is not an episode in this podcast's folder.", nameof(heldBy));
                }

                checkedList.Add(new PodcastHeldBy { EntryId = key, ItemId = held.ItemId });
            }

            return checkedList.ToArray();
        }

        /// <summary>
        /// A new feed list, checked: web addresses, a label each, none twice, a new one readable.
        /// </summary>
        /// <remarks>
        /// A feed already listed keeps the moment it was added; the feed the podcast
        /// was identified by has none, so it follows the way it always did; any other
        /// is added now, and brings only what it publishes from now on unless asked.
        /// </remarks>
        private async Task<PodcastFeedSource[]> CheckFeedsAsync(Podcast podcast, PodcastSubscription current, PodcastFeedSource[] feeds, CancellationToken cancellationToken)
        {
            var checkedFeeds = new List<PodcastFeedSource>(feeds.Length);
            foreach (var feed in feeds)
            {
                if (feed is null)
                {
                    throw new ArgumentException("A feed in the list is empty.", nameof(feeds));
                }

                var url = (feed.Url ?? string.Empty).Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new ArgumentException("A feed's address has to be a web address.", nameof(feeds));
                }

                var label = (feed.Label ?? string.Empty).Trim();
                if (label.Length is 0 or > MostLabelCharacters)
                {
                    throw new ArgumentException("Every feed needs a label of 1 to 40 characters, for routes to name it.", nameof(feeds));
                }

                if (checkedFeeds.Any(known => string.Equals(known.Label, label, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("Two feeds are labelled " + label + ".", nameof(feeds));
                }

                if (checkedFeeds.Any(known => SameFeed(known.Url, url)))
                {
                    throw new ArgumentException("The feed labelled " + label + " is listed twice.", nameof(feeds));
                }

                var before = (current.Feeds ?? Array.Empty<PodcastFeedSource>()).FirstOrDefault(known => SameFeed(known.Url, url));
                if (before is null && await _feeds.GetAsync(url, cancellationToken).ConfigureAwait(false) is null)
                {
                    throw new ArgumentException("The feed labelled " + label + " could not be read.", nameof(feeds));
                }

                checkedFeeds.Add(new PodcastFeedSource
                {
                    Url = url,
                    Label = label,
                    AddedAt = before is not null ? before.AddedAt : SameFeed(url, podcast.FeedUrl) ? null : DateTime.UtcNow,
                });
            }

            return checkedFeeds.ToArray();
        }

        /// <summary>
        /// What is still asked for after a pass: not what it fetched, gave up on, finds here already, or no feed lists any more.
        /// </summary>
        /// <remarks>An entry that failed and is still being tried keeps its place, so the retry files it where it was asked to go.</remarks>
        private static PodcastWantedEntry[] Settle(PodcastWantedEntry[]? wanted, PodcastFetchPlanResult plan, IReadOnlyCollection<string> fetched, IReadOnlyCollection<string> givenUp)
        {
            if (wanted is not { Length: > 0 })
            {
                return Array.Empty<PodcastWantedEntry>();
            }

            var listed = EntriesById(plan.Sources.Entries);
            var held = plan.Decision.Held.Select(entry => entry.Key).Where(key => key is not null).ToHashSet(StringComparer.Ordinal);
            return wanted
                .Where(asked => asked.Id is { } id
                    && listed.ContainsKey(id.Trim())
                    && !held.Contains(id.Trim())
                    && !fetched.Contains(id.Trim(), StringComparer.Ordinal)
                    && !givenUp.Contains(id.Trim(), StringComparer.Ordinal))
                .ToArray();
        }

        /// <summary>
        /// Which of a podcast's feeds could not be read this time, in a sentence; null when all could.
        /// </summary>
        private static string? UnreadSentence(PodcastSources sources)
        {
            var unread = sources.Feeds.Where(feed => feed.Feed is null).Select(feed => feed.Source.Label ?? "podcast's own").ToList();
            return unread.Count == 0 ? null : "The " + string.Join(", ", unread) + " feed could not be read this time.";
        }

        private static string? Join(string? first, string? second)
        {
            return first is null ? second : second is null ? first : first + " " + second;
        }

        private IReadOnlyList<PodcastLocalFile> LocalFiles(Podcast podcast)
        {
            var files = new List<PodcastLocalFile>();
            if (string.IsNullOrWhiteSpace(podcast.Path) || !Directory.Exists(podcast.Path))
            {
                return files;
            }

            var known = new Dictionary<string, PodcastEpisode>(StringComparer.Ordinal);
            foreach (var episode in podcast.GetRecursiveChildren(item => item is PodcastEpisode).OfType<PodcastEpisode>())
            {
                if (!string.IsNullOrEmpty(episode.Path))
                {
                    known.TryAdd(episode.Path, episode);
                }
            }

            foreach (var file in Directory.EnumerateFiles(podcast.Path, "*", SearchOption.AllDirectories))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.StartsWith('.', StringComparison.Ordinal) || !_namingOptions.AudioFileExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (new FileInfo(file).Length < SmallestEpisodeBytes)
                {
                    _logger.LogDebug("{File} is too small to be an episode and is not counted as one", file);
                    continue;
                }

                known.TryGetValue(file, out var episode);
                files.Add(new PodcastLocalFile(
                    Path.GetFileNameWithoutExtension(file),
                    episode?.Name,
                    episode?.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey),
                    episode?.RunTimeTicks is > 0 ? TimeSpan.FromTicks(episode.RunTimeTicks.Value) : null,
                    episode?.Id));
            }

            return files;
        }

        /// <summary>
        /// Whether a podcast's folder, or any folder in it, holds an episode already.
        /// </summary>
        /// <param name="folderPath">The podcast's folder.</param>
        /// <returns>True at the first audio file found.</returns>
        private bool HoldsAudio(string folderPath)
        {
            if (!Directory.Exists(folderPath))
            {
                return false;
            }

            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            return Directory.EnumerateFiles(folderPath, "*", options).Any(path => AudioFileParser.IsAudioFile(path, _namingOptions));
        }

        private Podcast? FindByFeed(string feedUrl)
        {
            return _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Podcast],
                Recursive = true,
                HasAnyProviderId = new Dictionary<string, string> { [Podcast.FeedProviderId] = feedUrl },
            }).OfType<Podcast>().FirstOrDefault();
        }

        /// <summary>
        /// The folder a new podcast goes in: the first podcasts library location this server can write to.
        /// </summary>
        /// <remarks>
        /// Writable, not merely first: a library can span a read-only mount and a
        /// writable one, and a folder made where nothing can be downloaded into it
        /// is an order that never arrives.
        /// </remarks>
        private string? PodcastsLibraryPath()
        {
            string? fallback = null;
            foreach (var folder in _libraryManager.GetVirtualFolders())
            {
                if (folder.CollectionType != CollectionTypeOptions.podcasts || folder.Locations is not { Length: > 0 })
                {
                    continue;
                }

                foreach (var location in folder.Locations)
                {
                    fallback ??= location;
                    if (IsWritable(location))
                    {
                        return location;
                    }
                }
            }

            return fallback;
        }

        private static bool IsWritable(string directory)
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            var probe = Path.Combine(directory, ".podcasts-write-probe-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (File.Create(probe))
                {
                }

                File.Delete(probe);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Whether a path is inside a folder, and not the folder itself.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="folder">The folder.</param>
        /// <returns>True when the path lies under the folder.</returns>
        private static bool IsInside(string path, string folder)
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.Ordinal) && full.Length > root.Length;
        }

        private static PodcastPreviewEpisode PreviewEpisode(PodcastFeedEpisode entry)
        {
            return new PodcastPreviewEpisode
            {
                Title = entry.Title,
                PublishedAt = entry.PublishedAt,
                RunTimeTicks = entry.Duration?.Ticks,
            };
        }

        private static string FolderNotKnownYet(string folderName)
        {
            return "A folder called " + folderName + " is already in the podcasts library, and which show it holds is not known yet. Rename it, or add the show again after the next library scan.";
        }

        private static string? ExistingFolder(string libraryPath, string name)
        {
            var wanted = PodcastTitleMatch.Normalise(name);
            if (wanted.Length == 0)
            {
                return null;
            }

            // An add makes the name's folder cut to fit the disk, so a long name is
            // looked for cut as well as whole: missed, the add would take the folder.
            var cut = PodcastTitleMatch.Normalise(PodcastFileNames.Folder(name));
            foreach (var directory in Directory.EnumerateDirectories(libraryPath))
            {
                var found = PodcastTitleMatch.Normalise(Path.GetFileName(directory));
                if (string.Equals(found, wanted, StringComparison.Ordinal) || (cut.Length > 0 && string.Equals(found, cut, StringComparison.Ordinal)))
                {
                    return directory;
                }
            }

            return null;
        }

        private void GiveFolderItsParentsOwner(string folderPath, string libraryPath)
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            try
            {
                File.SetUnixFileMode(folderPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.SetGroup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not set the mode of {Folder}", folderPath);
            }

            if (!OperatingSystem.IsLinux())
            {
                return;
            }

            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("chown", new[] { "--reference=" + libraryPath, folderPath })
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                });
                process?.WaitForExit(10_000);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                _logger.LogDebug(ex, "Could not give {Folder} its library's owner", folderPath);
            }
        }

        private async Task<Podcast> EnsureItemAsync(string folderPath, string libraryPath, string feedUrl, CancellationToken cancellationToken)
        {
            var podcast = _libraryManager.FindByPath(folderPath, true) as Podcast;
            if (podcast is null)
            {
                var parent = _libraryManager.FindByPath(libraryPath, true) as Folder
                    ?? throw new InvalidOperationException("The podcasts library's folder is not in the library yet; scan it first.");
                podcast = _libraryManager.ResolvePath(_fileSystem.GetDirectoryInfo(folderPath), parent, collectionType: CollectionType.podcasts) as Podcast
                    ?? throw new InvalidOperationException($"{folderPath} did not resolve as a podcast.");
                podcast.SetProviderId(Podcast.FeedProviderId, feedUrl);
                _libraryManager.CreateItem(podcast, parent);
                return podcast;
            }

            if (!SameFeed(podcast.FeedUrl, feedUrl))
            {
                podcast.SetProviderId(Podcast.FeedProviderId, feedUrl);
                await podcast.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
            }

            return podcast;
        }

        /// <summary>
        /// One import: the feeds a file listed and what became of each, read under one lock so a snapshot is whole.
        /// </summary>
        private sealed class ImportJob
        {
            public const string Reading = "reading";
            public const string Done = "done";
            public const string Failed = "failed";

            private readonly object _lock = new();
            private readonly List<ImportFeed> _feeds;
            private int _done;
            private int _fetching;

            public ImportJob(string id, IReadOnlyList<PodcastOpmlFeed> feeds, PodcastBackfill? order, bool organize, bool skipTrailers, DateTime startedAt, Guid? owner, bool keyholder)
            {
                Id = id;
                _feeds = feeds.Select(feed => new ImportFeed(feed.Title, feed.Url)).ToList();
                Order = order;
                Organize = organize;
                SkipTrailers = skipTrailers;
                StartedAt = startedAt;
                Owner = owner;
                Keyholder = keyholder;
            }

            public string Id { get; }

            public IReadOnlyList<ImportFeed> Feeds => _feeds;

            /// <summary>Gets what each new show fetches first, or null for the first download, decided per feed.</summary>
            public PodcastBackfill? Order { get; }

            /// <summary>Gets who started the import; only they or a keyholder may read it.</summary>
            public Guid? Owner { get; }

            /// <summary>Gets a value indicating whether a keyholder started it.</summary>
            public bool Keyholder { get; }

            public bool Organize { get; }

            /// <summary>Gets a value indicating whether each new show keeps its trailers and announcements out.</summary>
            public bool SkipTrailers { get; }

            public DateTime StartedAt { get; }

            public DateTime? FinishedAt { get; private set; }

            public string State { get; private set; } = Reading;

            public string? Error { get; private set; }

            public void Decided()
            {
                lock (_lock)
                {
                    _done++;
                }
            }

            public void Refuse(ImportFeed feed, string reason)
            {
                lock (_lock)
                {
                    feed.Outcome = ImportFeed.RefusedOutcome;
                    feed.Reason = reason;
                }
            }

            public void Named(ImportFeed feed, string title)
            {
                lock (_lock)
                {
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        feed.Title = title;
                    }
                }
            }

            public void AlreadyHere(ImportFeed feed, Guid podcastId, string reason, string? title)
            {
                lock (_lock)
                {
                    feed.Outcome = ImportFeed.AlreadyHereOutcome;
                    feed.Reason = reason;
                    feed.PodcastId = podcastId;
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        feed.Title = title;
                    }
                }
            }

            public void Added(ImportFeed feed, Guid podcastId, string? title)
            {
                lock (_lock)
                {
                    feed.Outcome = ImportFeed.AddedOutcome;
                    feed.PodcastId = podcastId;
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        feed.Title = title;
                    }
                }
            }

            public void Finish(string? error, DateTime at)
            {
                lock (_lock)
                {
                    State = error is null ? Done : Failed;
                    Error = error;
                    FinishedAt = at;
                }
            }

            public void FetchStarted()
            {
                lock (_lock)
                {
                    _fetching++;
                }
            }

            public int Count(string outcome)
            {
                lock (_lock)
                {
                    return _feeds.Count(feed => string.Equals(feed.Outcome, outcome, StringComparison.Ordinal));
                }
            }

            public PodcastImportStatus Snapshot()
            {
                lock (_lock)
                {
                    return new PodcastImportStatus
                    {
                        Id = Id,
                        State = State,
                        Error = Error,
                        Total = _feeds.Count,
                        Done = _done,
                        Added = _feeds.Count(feed => string.Equals(feed.Outcome, ImportFeed.AddedOutcome, StringComparison.Ordinal)),
                        Fetching = _fetching,
                        StartedAt = StartedAt,
                        FinishedAt = FinishedAt,
                        Feeds = _feeds.Select(feed => new PodcastImportFeed
                        {
                            Title = feed.Title,
                            FeedUrl = feed.Url,
                            Outcome = feed.Outcome,
                            Reason = feed.Reason,
                            PodcastId = feed.PodcastId,
                        }).ToList(),
                    };
                }
            }
        }

        /// <summary>
        /// One feed of an import. Written only through its job, under the job's lock.
        /// </summary>
        private sealed class ImportFeed
        {
            public const string WaitingOutcome = "waiting";
            public const string AddedOutcome = "added";
            public const string AlreadyHereOutcome = "alreadyHere";
            public const string RefusedOutcome = "refused";

            public ImportFeed(string title, string url)
            {
                Title = title;
                Url = url;
            }

            public string Title { get; set; }

            public string Url { get; }

            public string Outcome { get; set; } = WaitingOutcome;

            public string? Reason { get; set; }

            public Guid? PodcastId { get; set; }
        }
    }
}

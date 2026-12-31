using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Makes smaller copies of films and episodes as real files for EchoFin's downloads, one at a time, and keeps them
    /// within the cap and their keeping times.
    /// </summary>
    /// <remarks>
    /// A request joins a copy of the same item, version, profile and file (size and modified time) that is waiting,
    /// being made or made; otherwise it is admitted only if it fits under the cap, making room by taking copies every
    /// holder has fetched, oldest first, and answered Failed with the reason when it cannot. Copies are made in turn
    /// (<see cref="ConversionQueue"/>) by ffmpeg at the lowest priority, written as a .part file and renamed when
    /// complete, so an unfinished file is never served; the finished file's tracks are read back from the file itself.
    /// The phone that asked is woken by a silent notification when its copy is ready or has failed. What the server
    /// knows is kept in data/echofinconversions.json, so a restart makes nothing again that was finished, and starts
    /// again what was being made.
    /// </remarks>
    public sealed partial class ConversionService : IConversions, IHostedService, IDisposable
    {
        /// <summary>
        /// The sentence a request gets when the copies would not fit under the cap.
        /// </summary>
        public const string NoRoom = "The server has no room for smaller copies right now.";

        /// <summary>
        /// The sentence when ffmpeg could not make the copy.
        /// </summary>
        public const string CouldNotMake = "The server could not make a smaller copy of this file.";

        /// <summary>
        /// The sentence when the source went away before its copy was made.
        /// </summary>
        public const string SourceGone = "The file this copy was to be made from is not on the server any more.";

        /// <summary>
        /// The sentence when the copy came out shorter than its source.
        /// </summary>
        public const string CameOutShort = "The smaller copy came out shorter than the file it was made from, so it was not kept.";

        /// <summary>
        /// The sentence when ffmpeg stopped making progress.
        /// </summary>
        public const string Stalled = "Making the smaller copy stopped making progress, so it was stopped.";

        /// <summary>
        /// The sentence when the copies' folder cannot be written.
        /// </summary>
        public const string FolderUnreachable = "The server cannot reach the place it keeps smaller copies right now.";

        /// <summary>
        /// How long after the server starts before the first copy is begun: ffmpeg is found only once startup is done.
        /// </summary>
        public static readonly TimeSpan FirstWorkAfter = TimeSpan.FromSeconds(60);

        /// <summary>
        /// How often the keeping times are looked at when nothing else happens.
        /// </summary>
        public static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(10);

        /// <summary>
        /// How much shorter than its source a finished copy may be: the larger of this and one percent.
        /// </summary>
        public static readonly TimeSpan ShortestShortfall = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How long whether this server makes copies is remembered (it is asked with every public system info).
        /// </summary>
        public static readonly TimeSpan AvailabilityKeptFor = TimeSpan.FromMinutes(1);

        private readonly ILibraryManager _libraryManager;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly IUserManager _userManager;
        private readonly IMediaEncoder _mediaEncoder;
        private readonly IServerConfigurationManager _configurationManager;
        private readonly IPodcastPush _push;
        private readonly ILogger<ConversionService> _logger;
        private readonly IConversionEncoder _encoder;
        private readonly TimeProvider _time;
        private readonly ConversionStateFile _file;
        private readonly object _lock = new();
        private readonly object _availabilityLock = new();
        private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
        private readonly CancellationTokenSource _stopping = new();
        private ConversionStateData _state = new();
        private bool _loaded;
        private bool _disposed;
        private Task? _worker;
        private (Guid Id, CancellationTokenSource Cancel)? _running;
        private (DateTime At, string Folder, bool Available)? _availability;

        /// <summary>
        /// Initializes a new instance of the <see cref="ConversionService"/> class.
        /// </summary>
        /// <param name="libraryManager">The library manager, for the libraries' folders.</param>
        /// <param name="mediaSourceManager">The media source manager, for an item's versions.</param>
        /// <param name="userManager">The user manager.</param>
        /// <param name="mediaEncoder">The media encoder: ffmpeg, its encoders, and probing.</param>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <param name="push">The notifications, for the silent one to the phone that asked.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public ConversionService(
            ILibraryManager libraryManager,
            IMediaSourceManager mediaSourceManager,
            IUserManager userManager,
            IMediaEncoder mediaEncoder,
            IServerConfigurationManager configurationManager,
            IPodcastPush push,
            ILoggerFactory loggerFactory)
            : this(
                libraryManager,
                mediaSourceManager,
                userManager,
                mediaEncoder,
                configurationManager,
                push,
                loggerFactory?.CreateLogger<ConversionService>() ?? throw new ArgumentNullException(nameof(loggerFactory)),
                new FfmpegConversionEncoder(mediaEncoder, loggerFactory.CreateLogger<FfmpegConversionEncoder>()),
                TimeProvider.System,
                Path.Combine(configurationManager?.ApplicationPaths.DataPath ?? throw new ArgumentNullException(nameof(configurationManager)), ConversionStateFile.FileName))
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ConversionService"/> class, with its encoder, clock and file given,
        /// for tests.
        /// </summary>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="mediaSourceManager">The media source manager.</param>
        /// <param name="userManager">The user manager.</param>
        /// <param name="mediaEncoder">The media encoder.</param>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <param name="push">The notifications.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="encoder">What runs ffmpeg.</param>
        /// <param name="time">The clock.</param>
        /// <param name="statePath">The file the copies are recorded in.</param>
        internal ConversionService(
            ILibraryManager libraryManager,
            IMediaSourceManager mediaSourceManager,
            IUserManager userManager,
            IMediaEncoder mediaEncoder,
            IServerConfigurationManager configurationManager,
            IPodcastPush push,
            ILogger<ConversionService> logger,
            IConversionEncoder encoder,
            TimeProvider time,
            string statePath)
        {
            _libraryManager = libraryManager;
            _mediaSourceManager = mediaSourceManager;
            _userManager = userManager;
            _mediaEncoder = mediaEncoder;
            _configurationManager = configurationManager;
            _push = push;
            _logger = logger;
            _encoder = encoder;
            _time = time;
            _file = new ConversionStateFile(statePath, logger);
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        /// <inheritdoc />
        public IReadOnlyList<ConversionProfileInfo>? Profiles()
        {
            return IsAvailable(Configuration()) ? ConversionProfiles.All.Select(ConversionProfiles.Info).ToList() : null;
        }

        /// <inheritdoc />
        public Task<ConversionInfo> RequestAsync(User user, Video item, string mediaSourceId, ConversionProfile profile, string? pushToken, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(user);
            ArgumentNullException.ThrowIfNull(item);

            var configuration = Configuration();
            if (!IsAvailable(configuration))
            {
                throw new InvalidOperationException("This server does not make smaller copies.");
            }

            // The version, as a file on the server as it is now: its size and time are part of the key.
            var source = _mediaSourceManager.GetStaticMediaSources(item, false, user)
                .FirstOrDefault(candidate => SameSource(candidate.Id, mediaSourceId))
                ?? throw new ArgumentException("That version is not one of this item's.", nameof(mediaSourceId));
            if (source.Protocol != MediaProtocol.File || string.IsNullOrEmpty(source.Path))
            {
                throw new ArgumentException("That version is not a file on the server, so no smaller copy can be made of it.", nameof(mediaSourceId));
            }

            var file = new FileInfo(source.Path);
            if (!file.Exists)
            {
                throw new ArgumentException("That version's file is not on the server right now.", nameof(mediaSourceId));
            }

            var key = ConversionKey.Make(item.Id, source.Id, profile, file.Length, file.LastWriteTimeUtc);
            var token = PodcastPushService.NormalToken(pushToken);
            var now = Now;
            ConversionRecord record;
            IReadOnlyList<ConversionRecord> evicted = Array.Empty<ConversionRecord>();
            lock (_lock)
            {
                Load();
                Housekeep(configuration, now, false);
                var existing = _state.Conversions.FirstOrDefault(candidate => candidate.State != ConversionState.Failed && ConversionKey.Of(candidate).Equals(key));
                if (existing is not null)
                {
                    // The same copy, waiting, being made or made: this user holds it too.
                    Hold(existing, user.Id, token, now);
                    Save();
                    _logger.LogInformation("Smaller copies: {User} joins {Id} ({Name}, {Profile}, {State})", user.Username, Id(existing), existing.Name, existing.Profile, existing.State);
                    return Task.FromResult(Info(existing));
                }

                record = new ConversionRecord
                {
                    Id = NewId(),
                    ItemId = item.Id,
                    MediaSourceId = source.Id,
                    Profile = profile,
                    SourcePath = source.Path,
                    SourceSize = key.SourceSize,
                    SourceModified = key.SourceModified,
                    RunTimeTicks = source.RunTimeTicks ?? item.RunTimeTicks,
                    Name = item.Name ?? string.Empty,
                    CreatedAt = now,
                    EstimatedBytes = Estimate(source, profile, key.SourceSize),
                };
                Hold(record, user.Id, token, now);

                // The same file found too big to fit before (when it was read, or when it was made) says how big it really
                // is: room is held for that much, so it is refused now rather than made again only to be thrown away.
                var foundBefore = _state.Conversions
                    .Where(candidate => candidate.State == ConversionState.Failed && candidate.Reason == NoRoom && ConversionKey.Of(candidate).Equals(key))
                    .Select(candidate => candidate.EstimatedBytes)
                    .DefaultIfEmpty(0)
                    .Max();
                record.EstimatedBytes = Math.Max(record.EstimatedBytes, foundBefore);
                var room = ConversionRoom.MakeRoom(_state.Conversions, record.EstimatedBytes, CapBytes(configuration));
                if (room is null)
                {
                    // Recorded, so the phone can read why; never made, and a later request tries again.
                    record.State = ConversionState.Failed;
                    record.Reason = NoRoom;
                    record.FinishedAt = now;
                    _state.Conversions.Add(record);
                    Save();
                    _logger.LogInformation("Smaller copies: no room for {Name} ({Profile}, about {Megabytes} MB) under the {Cap} GB cap", record.Name, profile, record.EstimatedBytes / 1_000_000, configuration.CapGigabytes);
                    return Task.FromResult(Info(record));
                }

                evicted = room;
                foreach (var taken in room)
                {
                    _state.Conversions.Remove(taken);
                }

                record.State = ConversionState.Queued;
                _state.Conversions.Add(record);
                Save();
            }

            foreach (var taken in evicted)
            {
                DeleteFiles(configuration.Folder, taken, "to make room");
            }

            _logger.LogInformation("Smaller copies: {User} asks for {Id} ({Name}, {Profile}, about {Megabytes} MB)", user.Username, Id(record), record.Name, profile, record.EstimatedBytes / 1_000_000);
            _wake.Release();
            lock (_lock)
            {
                return Task.FromResult(Info(record));
            }
        }

        /// <inheritdoc />
        public ConversionInfo? Get(Guid userId, Guid conversionId)
        {
            lock (_lock)
            {
                Load();
                var record = Held(userId, conversionId);
                return record is null ? null : Info(record);
            }
        }

        /// <inheritdoc />
        public ConversionFile? GetFile(Guid userId, Guid conversionId)
        {
            var configuration = Configuration();
            lock (_lock)
            {
                Load();
                var record = Held(userId, conversionId);
                if (record is not { State: ConversionState.Ready, Bytes: { } bytes, ETag: { } etag } || string.IsNullOrEmpty(configuration.Folder))
                {
                    return null;
                }

                // Taken with the lookup, under the same lock: nothing can take or let the copy go between the two.
                record.Sending++;
                return new ConversionFile(Path.Combine(configuration.Folder, record.FileName()), bytes, etag, record.FinishedAt ?? record.CreatedAt, DownloadName(record))
                {
                    Lease = new SendingLease(this, record),
                };
            }
        }

        /// <inheritdoc />
        public void MarkFetched(Guid userId, Guid conversionId)
        {
            lock (_lock)
            {
                Load();
                var record = Held(userId, conversionId);
                if (record is not { State: ConversionState.Ready })
                {
                    return;
                }

                var now = Now;
                record.Holds.First(hold => hold.UserId.Equals(userId)).FetchedAt = now;
                record.LastFetchedAt = now;
                Save();
                _logger.LogInformation("Smaller copies: {Id} ({Name}) fetched whole by user {User}", Id(record), record.Name, userId.ToString("N", CultureInfo.InvariantCulture));
            }
        }

        /// <inheritdoc />
        public bool Release(Guid userId, Guid conversionId)
        {
            ConversionRecord? gone = null;
            lock (_lock)
            {
                Load();
                var record = Held(userId, conversionId);
                if (record is null)
                {
                    return false;
                }

                record.Holds.RemoveAll(hold => hold.UserId.Equals(userId));
                if (record.Holds.Count == 0)
                {
                    // Nobody else holds it: it goes now, and one being made is stopped.
                    _state.Conversions.Remove(record);
                    gone = record;
                    if (_running is { } running && running.Id.Equals(record.Id))
                    {
                        running.Cancel.Cancel();
                    }
                }

                Save();
            }

            if (gone is not null)
            {
                DeleteFiles(Configuration().Folder, gone, "nobody holds it any more");
            }

            return true;
        }

        /// <inheritdoc />
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                Load();
            }

            _worker = Task.Run(() => WorkAsync(_stopping.Token), CancellationToken.None);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return;
            }

            await _stopping.CancelAsync().ConfigureAwait(false);
            if (_worker is { } worker)
            {
                try
                {
                    await worker.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The host would not wait any longer; the copy being made starts again next time.
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            // The container disposes it once for each way it is registered (itself, IConversions, the hosted service).
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopping.Cancel();
            _stopping.Dispose();
            _wake.Dispose();
        }

        /// <summary>
        /// What a copy will take: its bitrate over its length, with a margin. With no length known, the source's own size,
        /// which a smaller copy does not get past in practice; it used to be 2 MB, which let a copy of any size in under the
        /// cap. The cap is checked again once the file has been read and once the copy is finished.
        /// </summary>
        /// <param name="bitrate">The copy's bitrate in bits a second, from its plan.</param>
        /// <param name="runTimeTicks">How long the source runs, or null when unknown.</param>
        /// <param name="sourceSize">The source file's size in bytes.</param>
        /// <returns>The bytes to hold room for.</returns>
        internal static long EstimateBytes(long bitrate, long? runTimeTicks, long sourceSize)
        {
            var seconds = TimeSpan.FromTicks(runTimeTicks ?? 0).TotalSeconds;
            if (seconds <= 0)
            {
                return sourceSize + 2_000_000;
            }

            return (long)(bitrate * seconds / 8 * 1.05) + 2_000_000;
        }

        /// <summary>
        /// Makes the next waiting copy, if there is one: the worker's one step, and what the tests drive directly.
        /// </summary>
        /// <param name="cancellationToken">Stops the work; the copy being made then waits to start again.</param>
        /// <returns>True when a copy was begun (made or failed); false when nothing waited.</returns>
        internal async Task<bool> MakeNextAsync(CancellationToken cancellationToken)
        {
            var configuration = Configuration();
            ConversionRecord record;
            CancellationTokenSource cancel;
            lock (_lock)
            {
                Load();
                Housekeep(configuration, Now, false);
                if (!IsAvailable(configuration) || string.IsNullOrEmpty(_mediaEncoder.EncoderPath))
                {
                    return false;
                }

                if (ConversionQueue.Next(_state.Conversions, _state.LastTurns) is not { } next)
                {
                    return false;
                }

                record = next.Record;
                _state.Turn++;
                _state.LastTurns[next.UserId] = _state.Turn;
                record.State = ConversionState.Converting;
                record.StartedAt = Now;
                record.Progress = 0;
                Save();
                cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _running = (record.Id, cancel);
            }

            try
            {
                (ConversionRecord Record, ConversionState State) outcome;
                try
                {
                    outcome = await MakeAsync(record, configuration, cancel.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Anything else (the source unreadable, the share gone mid-way): failed, never left being made forever.
                    _logger.LogError(ex, "Smaller copies: making {Id} ({Name}) hit a problem", Id(record), record.Name);
                    DeletePart(configuration.Folder, record);
                    outcome = Fail(record, CouldNotMake);
                }

                await TellAsync(outcome, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                lock (_lock)
                {
                    if (_state.Conversions.Contains(record))
                    {
                        // The server is stopping: it starts again from the beginning next time.
                        record.State = ConversionState.Queued;
                        record.Progress = 0;
                        record.StartedAt = null;
                        Save();
                    }
                }

                DeletePart(configuration.Folder, record);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
            }
            finally
            {
                lock (_lock)
                {
                    _running = null;
                }

                cancel.Dispose();
            }

            return true;
        }

        /// <summary>
        /// Lets go of what has run out of time; called with every request, and by the worker.
        /// </summary>
        /// <param name="configuration">The keeping times and folder.</param>
        /// <param name="now">Now.</param>
        /// <param name="checkFiles">Whether to look on disk for finished copies whose files have gone: the worker does,
        /// a request never does (the folder is on a network share, and a request must not wait on it).</param>
        internal void Housekeep(ConversionConfiguration configuration, DateTime now, bool checkFiles)
        {
            var gone = new List<(ConversionRecord Record, string Why)>();
            lock (_lock)
            {
                Load();
                var known = new Dictionary<Guid, bool>();
                foreach (var record in _state.Conversions.ToList())
                {
                    // A hold of somebody no longer on the server is let go.
                    record.Holds.RemoveAll(hold => !UserExists(hold.UserId, known));
                    var why = record.State switch
                    {
                        ConversionState.Queued when record.Holds.Count == 0 => "nobody holds it any more",
                        ConversionState.Ready or ConversionState.Failed when record.Sending == 0 && ConversionRoom.ExpiresAt(record, configuration) is { } at && at <= now => "its keeping time is over",
                        ConversionState.Ready when checkFiles && !string.IsNullOrEmpty(configuration.Folder) && !File.Exists(Path.Combine(configuration.Folder, record.FileName())) => "its file is gone",
                        _ => null,
                    };
                    if (why is not null)
                    {
                        _state.Conversions.Remove(record);
                        gone.Add((record, why));
                    }
                }

                if (gone.Count > 0)
                {
                    Save();
                }
            }

            foreach (var (record, why) in gone)
            {
                DeleteFiles(configuration.Folder, record, why);
            }
        }

        /// <summary>
        /// Removes files in the copies' folder that no finished copy names: left by a crash, or by a state file put
        /// aside. Only the server's own names (32 hexadecimal digits, .mkv or .mkv.part) are touched, never anything else
        /// in the folder, and nothing below it. Done by the worker before it makes anything.
        /// </summary>
        /// <param name="folder">The copies' folder.</param>
        internal void Sweep(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return;
            }

            HashSet<string> kept;
            lock (_lock)
            {
                Load();
                kept = _state.Conversions.Where(record => record.State == ConversionState.Ready).Select(record => record.FileName()).ToHashSet(StringComparer.Ordinal);
                if (_running is { } running)
                {
                    kept.Add(running.Id.ToString("N", CultureInfo.InvariantCulture) + ".mkv.part");
                }
            }

            foreach (var path in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(path);
                if (OurFile().IsMatch(name) && !kept.Contains(name))
                {
                    TryDelete(path);
                    _logger.LogInformation("Smaller copies: {Name} removed, no copy names it", name);
                }
            }
        }

        /// <summary>
        /// The copy's id as a request from another user can never guess: 128 random bits.
        /// </summary>
        private static Guid NewId() => new(RandomNumberGenerator.GetBytes(16));

        private static string Id(ConversionRecord record) => record.Id.ToString("N", CultureInfo.InvariantCulture);

        private static bool SameSource(string? one, string? other)
        {
            static string Plain(string? id) => (id ?? string.Empty).Replace("-", string.Empty, StringComparison.Ordinal);

            return string.Equals(Plain(one), Plain(other), StringComparison.OrdinalIgnoreCase);
        }

        private static void Hold(ConversionRecord record, Guid userId, string? token, DateTime now)
        {
            var hold = record.Holds.FirstOrDefault(candidate => candidate.UserId.Equals(userId));
            if (hold is null)
            {
                record.Holds.Add(new ConversionHold { UserId = userId, PushToken = token, AskedAt = now });
                return;
            }

            // Asking again keeps the user's place, and wakes the device that asked last.
            if (token is not null)
            {
                hold.PushToken = token;
            }
        }

        private static long CapBytes(ConversionConfiguration configuration) => (long)configuration.CapGigabytes * 1_000_000_000;

        private static long Estimate(MediaSourceInfo source, ConversionProfile profile, long sourceSize)
        {
            // The library's own reading of the tracks is enough for the size; the file is read again just before it is made.
            var plan = ConversionArguments.Build(new ConversionInput
            {
                SourcePath = source.Path,
                OutputPath = "estimate",
                Profile = profile,
                Streams = source.MediaStreams ?? new List<MediaStream>(),
            });
            return EstimateBytes(plan.Bitrate, source.RunTimeTicks, sourceSize);
        }

        /// <summary>
        /// The source's bitrate as probing gave it, or worked out from its size and length when probing gave none.
        /// </summary>
        private static long? SourceBitrate(MediaSourceInfo probed)
        {
            if (probed.Bitrate is > 0)
            {
                return probed.Bitrate;
            }

            var seconds = TimeSpan.FromTicks(probed.RunTimeTicks ?? 0).TotalSeconds;
            return probed.Size is > 0 && seconds > 0 ? (long)(probed.Size.Value * 8 / seconds) : null;
        }

        private static string DownloadName(ConversionRecord record)
        {
            var name = UnsafeInName().Replace(record.Name, " ").Trim();
            return (name.Length == 0 ? "Smaller copy" : name) + " (" + record.Profile + ").mkv";
        }

        [GeneratedRegex("[\\x00-\\x1f\"*/:<>?\\\\|]+")]
        private static partial Regex UnsafeInName();

        [GeneratedRegex("^[0-9a-f]{32}\\.mkv(\\.part)?$")]
        private static partial Regex OurFile();

        private ConversionConfiguration Configuration()
        {
            return _configurationManager.GetConfiguration<ConversionConfiguration>(ConversionConfigurationStore.StoreKey).Bounded();
        }

        private bool IsAvailable(ConversionConfiguration configuration)
        {
            if (string.IsNullOrEmpty(configuration.Folder))
            {
                return false;
            }

            var now = Now;
            lock (_availabilityLock)
            {
                if (_availability is { } known && known.Folder == configuration.Folder && now - known.At < AvailabilityKeptFor)
                {
                    return known.Available;
                }
            }

            // Asked with every public system info, so it never throws: anything going wrong reads as no copies.
            bool available;
            try
            {
                available = _mediaEncoder.SupportsEncoder(ConversionArguments.VideoEncoder);
                if (available && ConversionFolders.Problem(configuration.Folder, LibraryFolders()) is { } problem)
                {
                    _logger.LogWarning("Smaller copies are off: {Problem}", problem);
                    available = false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Smaller copies are off: whether they can be made could not be worked out");
                available = false;
            }

            lock (_availabilityLock)
            {
                _availability = (now, configuration.Folder, available);
            }

            return available;
        }

        private List<string> LibraryFolders()
        {
            return _libraryManager.GetVirtualFolders()
                .SelectMany(folder => folder.Locations ?? Array.Empty<string>())
                .Where(location => !string.IsNullOrWhiteSpace(location))
                .ToList();
        }

        private bool UserExists(Guid userId, Dictionary<Guid, bool> known)
        {
            if (userId.Equals(Guid.Empty))
            {
                return false;
            }

            if (!known.TryGetValue(userId, out var exists))
            {
                exists = _userManager.GetUserById(userId) is not null;
                known[userId] = exists;
            }

            return exists;
        }

        private ConversionRecord? Held(Guid userId, Guid conversionId)
        {
            return _state.Conversions.FirstOrDefault(record => record.Id.Equals(conversionId) && record.Holds.Any(hold => hold.UserId.Equals(userId)));
        }

        private ConversionInfo Info(ConversionRecord record)
        {
            int? position = null;
            if (record.State == ConversionState.Queued)
            {
                var order = ConversionQueue.Order(_state.Conversions, _state.LastTurns, _state.Turn);
                var ahead = order.ToList().IndexOf(record);
                position = Math.Max(0, ahead) + (_running is null ? 0 : 1);
            }

            var ready = record.State == ConversionState.Ready;
            return new ConversionInfo
            {
                Id = record.Id,
                ItemId = record.ItemId,
                MediaSourceId = record.MediaSourceId,
                Profile = record.Profile,
                State = record.State,
                Progress = ready ? 100 : record.Progress,
                QueuePosition = position,
                EstimatedBytes = record.EstimatedBytes,
                Bytes = ready ? record.Bytes : null,
                ETag = ready ? record.ETag : null,
                Streams = ready ? record.Streams : null,
                Reason = record.State == ConversionState.Failed ? record.Reason : null,
            };
        }

        private void Load()
        {
            if (_loaded)
            {
                return;
            }

            _state = _file.Read();
            _loaded = true;

            // Anything being made when the server stopped starts again from the beginning (the worker's sweep removes its .part).
            foreach (var record in _state.Conversions.Where(record => record.State == ConversionState.Converting))
            {
                record.State = ConversionState.Queued;
                record.Progress = 0;
                record.StartedAt = null;
            }
        }

        private void Save()
        {
            try
            {
                _file.Write(_state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Smaller copies: what the server knows about them could not be saved");
            }
        }

        private async Task WorkAsync(CancellationToken stopping)
        {
            try
            {
                await Task.Delay(FirstWorkAfter, _time, stopping).ConfigureAwait(false);
                try
                {
                    Sweep(Configuration().Folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Smaller copies: the copies' folder could not be looked through");
                }

                while (!stopping.IsCancellationRequested)
                {
                    try
                    {
                        while (await MakeNextAsync(stopping).ConfigureAwait(false))
                        {
                            // One copy at a time, until none waits.
                        }

                        Housekeep(Configuration(), Now, true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Smaller copies: the worker hit a problem; it carries on");
                    }

                    await _wake.WaitAsync(LookEvery, stopping).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException && stopping.IsCancellationRequested)
            {
                // The server is stopping.
            }
        }

        private async Task<(ConversionRecord Record, ConversionState State)> MakeAsync(ConversionRecord record, ConversionConfiguration configuration, CancellationToken cancellationToken)
        {
            var folder = configuration.Folder;
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Smaller copies: {Folder} cannot be written", folder);
                return Fail(record, FolderUnreachable);
            }

            // The file as it is now: one replaced while it waited is the one made (its time and size become the key's).
            var source = new FileInfo(record.SourcePath);
            if (!source.Exists)
            {
                return Fail(record, SourceGone);
            }

            if (source.Length != record.SourceSize || source.LastWriteTimeUtc != record.SourceModified)
            {
                lock (_lock)
                {
                    record.SourceSize = source.Length;
                    record.SourceModified = source.LastWriteTimeUtc;
                    Save();
                }
            }

            var probed = await _mediaEncoder.GetMediaInfo(
                new MediaInfoRequest
                {
                    MediaSource = new MediaSourceInfo { Path = record.SourcePath, Protocol = MediaProtocol.File, Id = record.MediaSourceId },
                    MediaType = DlnaProfileType.Video,
                    ExtractChapters = false,
                },
                cancellationToken).ConfigureAwait(false);

            var part = Path.Combine(folder, record.PartName());
            var options = _configurationManager.GetEncodingOptions();
            ConversionPlan plan;
            try
            {
                plan = ConversionArguments.Build(new ConversionInput
                {
                    SourcePath = record.SourcePath,
                    OutputPath = part,
                    Profile = record.Profile,
                    Streams = probed.MediaStreams ?? new List<MediaStream>(),
                    Attachments = probed.MediaAttachments ?? new List<MediaAttachment>(),
                    SourceBitrate = SourceBitrate(probed),
                    HardwareDecodingCodecs = options.HardwareAccelerationType == HardwareAccelerationType.rkmpp ? options.HardwareDecodingCodecs ?? Array.Empty<string>() : Array.Empty<string>(),
                    TonemapAlgorithm = options.TonemappingAlgorithm.ToString().ToLowerInvariant(),
                    TonemapPeak = options.TonemappingPeak,
                    TonemapDesat = options.TonemappingDesat,
                    DownmixBoost = options.DownMixAudioBoost,
                });
            }
            catch (ArgumentException ex)
            {
                return Fail(record, ConversionReason.Of(ex));
            }

            var runTime = probed.RunTimeTicks ?? record.RunTimeTicks;

            // Estimated again from the file as it was just read: the request's estimate came from the library's reading of
            // it, which can be out of date or have no length at all. A copy that will not fit now is not started.
            if (!Reserve(record, EstimateBytes(plan.Bitrate, runTime, record.SourceSize), configuration))
            {
                return Fail(record, NoRoom);
            }

            _logger.LogInformation(
                "Smaller copies: making {Id} ({Name}, {Profile}): {Kept} tracks kept, picture {Width}x{Height}{Copied}{Hardware}{Tonemapped}{LeftOut}",
                Id(record),
                record.Name,
                record.Profile,
                plan.Kept.Count,
                plan.Width,
                plan.Height,
                plan.VideoCopied ? " copied as it is" : string.Empty,
                plan.HardwareDecoded ? ", decoded in hardware" : (plan.VideoCopied ? string.Empty : ", decoded in software"),
                plan.Tonemapped ? ", HDR tone-mapped to SDR" : string.Empty,
                plan.LeftOut.Count == 0 ? string.Empty : "; left out: " + string.Join("; ", plan.LeftOut));
            _logger.LogDebug("Smaller copies: ffmpeg {Arguments}", string.Join(' ', plan.Arguments));

            var started = Now;
            var result = await _encoder.RunAsync(
                plan.Arguments,
                at =>
                {
                    lock (_lock)
                    {
                        record.Progress = ConversionProgress.Percent(at, runTime);
                    }
                },
                cancellationToken).ConfigureAwait(false);

            if (result.Stalled || result.ExitCode != 0 || !File.Exists(part))
            {
                _logger.LogWarning("Smaller copies: ffmpeg ended {Code} for {Id} ({Name}): {Errors}", result.ExitCode, Id(record), record.Name, result.ErrorTail);
                DeletePart(folder, record);
                return Fail(record, result.Stalled ? Stalled : CouldNotMake);
            }

            // What is actually in the file, read from it: the phone keeps this list and its audio description choice reads it.
            var made = await _mediaEncoder.GetMediaInfo(
                new MediaInfoRequest
                {
                    MediaSource = new MediaSourceInfo { Path = part, Protocol = MediaProtocol.File, Id = Id(record) },
                    MediaType = DlnaProfileType.Video,
                    ExtractChapters = false,
                },
                cancellationToken).ConfigureAwait(false);
            if (runTime is > 0 && made.RunTimeTicks is { } madeTicks)
            {
                var shortfall = TimeSpan.FromTicks(runTime.Value - madeTicks);
                var allowed = TimeSpan.FromTicks(Math.Max(ShortestShortfall.Ticks, runTime.Value / 100));
                if (shortfall > allowed)
                {
                    _logger.LogWarning("Smaller copies: {Id} ({Name}) came out {Seconds:0} s short", Id(record), record.Name, shortfall.TotalSeconds);
                    DeletePart(folder, record);
                    return Fail(record, CameOutShort);
                }
            }

            var finished = Path.Combine(folder, record.FileName());
            File.Move(part, finished, overwrite: true);
            var bytes = new FileInfo(finished).Length;

            // The finished size against the cap, before anybody can fetch it: room is made from copies everyone has, as for a
            // request. A copy that came out over its estimate and does not fit even then is not kept.
            var estimated = record.EstimatedBytes;
            if (!Reserve(record, bytes, configuration))
            {
                _logger.LogWarning("Smaller copies: {Id} ({Name}) came out at {Megabytes} MB, over its estimate of {Estimate} MB, and does not fit under the {Cap} GB cap", Id(record), record.Name, bytes / 1_000_000, estimated / 1_000_000, configuration.CapGigabytes);
                TryDelete(finished);
                return Fail(record, NoRoom);
            }

            lock (_lock)
            {
                record.State = ConversionState.Ready;
                record.Progress = 100;
                record.Bytes = bytes;
                record.ETag = "\"" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + "\"";
                record.Streams = made.MediaStreams?.ToList() ?? new List<MediaStream>();
                record.FinishedAt = Now;
                if (!_state.Conversions.Contains(record))
                {
                    // Let go while it was being made: nobody wants it.
                    TryDelete(finished);
                    return (record, ConversionState.Failed);
                }

                Save();
            }

            var took = Now - started;
            var speed = runTime is > 0 && took > TimeSpan.Zero ? TimeSpan.FromTicks(runTime.Value) / took : 0;
            _logger.LogInformation("Smaller copies: {Id} ({Name}, {Profile}) ready, {Megabytes} MB in {Minutes:0.0} minutes ({Speed:0.0} times real time)", Id(record), record.Name, record.Profile, bytes / 1_000_000, took.TotalMinutes, speed);
            return (record, ConversionState.Ready);
        }

        /// <summary>
        /// Holds room under the cap for a copy at a size, taking finished copies everyone has (oldest first) when it needs
        /// to, exactly as a request does.
        /// </summary>
        /// <param name="record">The copy.</param>
        /// <param name="bytes">Its size, estimated or made.</param>
        /// <param name="configuration">The cap and the folder.</param>
        /// <returns>False when it does not fit even with every copy that may go taken; then nothing is taken, and the size
        /// is kept on the copy, so a request for the same file later holds room for that much.</returns>
        private bool Reserve(ConversionRecord record, long bytes, ConversionConfiguration configuration)
        {
            IReadOnlyList<ConversionRecord>? taken;
            lock (_lock)
            {
                var others = _state.Conversions.Where(other => !ReferenceEquals(other, record)).ToList();
                taken = ConversionRoom.MakeRoom(others, bytes, CapBytes(configuration));
                record.EstimatedBytes = bytes;
                if (taken is null)
                {
                    return false;
                }

                foreach (var gone in taken)
                {
                    _state.Conversions.Remove(gone);
                }

                Save();
            }

            foreach (var gone in taken)
            {
                DeleteFiles(configuration.Folder, gone, "to make room");
            }

            return true;
        }

        private void EndSending(ConversionRecord record)
        {
            lock (_lock)
            {
                record.Sending = Math.Max(0, record.Sending - 1);
            }
        }

        private (ConversionRecord Record, ConversionState State) Fail(ConversionRecord record, string reason)
        {
            lock (_lock)
            {
                record.State = ConversionState.Failed;
                record.Reason = reason;
                record.FinishedAt = Now;
                Save();
            }

            _logger.LogInformation("Smaller copies: {Id} ({Name}) failed: {Reason}", Id(record), record.Name, reason);
            return (record, ConversionState.Failed);
        }

        private async Task TellAsync((ConversionRecord Record, ConversionState State) outcome, CancellationToken cancellationToken)
        {
            List<ConversionHold> holds;
            lock (_lock)
            {
                if (!_state.Conversions.Contains(outcome.Record))
                {
                    return;
                }

                holds = outcome.Record.Holds.Where(hold => hold.PushToken is not null).ToList();
            }

            var notice = new ConversionNotice(outcome.Record.Id, outcome.Record.ItemId, outcome.State);
            foreach (var hold in holds)
            {
                try
                {
                    await _push.SendConversionNoticeAsync(hold.UserId, hold.PushToken!, notice, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Smaller copies: the phone that asked for {Id} could not be told", Id(outcome.Record));
                }
            }
        }

        private void DeleteFiles(string folder, ConversionRecord record, string why)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            TryDelete(Path.Combine(folder, record.FileName()));
            TryDelete(Path.Combine(folder, record.PartName()));
            _logger.LogInformation("Smaller copies: {Id} ({Name}, {Profile}) removed: {Why}", Id(record), record.Name, record.Profile, why);
        }

        private void DeletePart(string folder, ConversionRecord record)
        {
            if (!string.IsNullOrEmpty(folder))
            {
                TryDelete(Path.Combine(folder, record.PartName()));
            }
        }

        private void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Smaller copies: {Path} could not be removed", path);
            }
        }

        /// <summary>
        /// One answer sending a copy's file: the copy is held for as long as it lasts. Disposed more than once, it lets go once.
        /// </summary>
        private sealed class SendingLease : IDisposable
        {
            private readonly ConversionService _service;
            private readonly ConversionRecord _record;
            private int _ended;

            public SendingLease(ConversionService service, ConversionRecord record)
            {
                _service = service;
                _record = record;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _ended, 1) == 0)
                {
                    _service.EndSending(_record);
                }
            }
        }
    }
}

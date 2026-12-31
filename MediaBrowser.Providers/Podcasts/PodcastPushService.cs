using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Podcasts;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// New-episode notifications: the registry (<see cref="PodcastPushStore"/>), who is told what, and the sending (<see cref="ApnsClient"/>).
    /// </summary>
    /// <remarks>
    /// The key is read the first time something is sent; until it can be, devices
    /// and choices are still kept, and nothing is sent (one log line says why).
    /// A user is told only about a show they can see in the library, on every one
    /// of their devices. A device Apple says is no good is dropped; one that cannot
    /// be reached this time is kept. All the sending for one show's pass is bounded
    /// by <see cref="LongestAnnouncement"/>, and the fetcher does not wait for it,
    /// so Apple being slow holds up no fetching.
    /// </remarks>
    public sealed class PodcastPushService : IPodcastPush, IDisposable
    {
        /// <summary>
        /// The longest the notifications for one show's pass may take.
        /// </summary>
        public static readonly TimeSpan LongestAnnouncement = TimeSpan.FromSeconds(60);

        /// <summary>
        /// The longest an administrator's test may take: well inside what the proxy in front waits for an answer.
        /// </summary>
        public static readonly TimeSpan LongestTest = TimeSpan.FromSeconds(30);

        /// <summary>
        /// How long after a key that could not be read it is tried again.
        /// </summary>
        public static readonly TimeSpan KeyRetry = TimeSpan.FromMinutes(5);

        /// <summary>
        /// The longest one notice from another service may take: the service waits for the answer.
        /// </summary>
        public static readonly TimeSpan LongestNotice = TimeSpan.FromSeconds(30);

        private readonly IUserManager _userManager;
        private readonly ILibraryManager _libraryManager;
        private readonly IServerApplicationHost _appHost;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<PodcastPushService> _logger;
        private readonly ILoggerFactory _loggerFactory;
        private readonly TimeProvider _time;
        private readonly ApnsSettings _settings;
        private readonly PodcastPushStore _store;
        private readonly TimeSpan _requestTimeout;
        private readonly object _senderLock = new();
        private DateTime? _keyFailedAt;
        private string? _problem;
        private ApnsToken? _token;
        private ApnsClient? _sender;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastPushService"/> class.
        /// </summary>
        /// <param name="userManager">The user manager.</param>
        /// <param name="libraryManager">The library manager, for whether a user can see a show.</param>
        /// <param name="appHost">The server, for its id.</param>
        /// <param name="configurationManager">The configuration manager, for where the registry is kept.</param>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public PodcastPushService(
            IUserManager userManager,
            ILibraryManager libraryManager,
            IServerApplicationHost appHost,
            IServerConfigurationManager configurationManager,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory)
            : this(
                userManager,
                libraryManager,
                appHost,
                httpClientFactory,
                loggerFactory,
                Path.Combine(configurationManager?.ApplicationPaths.ConfigurationDirectoryPath ?? throw new ArgumentNullException(nameof(configurationManager)), PodcastPushStore.FileName),
                ApnsSettings.FromEnvironment(Environment.GetEnvironmentVariable),
                TimeProvider.System,
                ApnsClient.RequestTimeout)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastPushService"/> class, with its file, settings and clock given, for tests.
        /// </summary>
        /// <param name="userManager">The user manager.</param>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="appHost">The server.</param>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        /// <param name="storePath">The registry's file.</param>
        /// <param name="settings">Where to send and with which key.</param>
        /// <param name="time">The clock.</param>
        /// <param name="requestTimeout">How long one request to Apple may take.</param>
        internal PodcastPushService(
            IUserManager userManager,
            ILibraryManager libraryManager,
            IServerApplicationHost appHost,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            string storePath,
            ApnsSettings settings,
            TimeProvider time,
            TimeSpan requestTimeout)
        {
            ArgumentNullException.ThrowIfNull(loggerFactory);

            _userManager = userManager;
            _libraryManager = libraryManager;
            _appHost = appHost;
            _httpClientFactory = httpClientFactory;
            _loggerFactory = loggerFactory;
            _logger = loggerFactory.CreateLogger<PodcastPushService>();
            _time = time;
            _settings = settings;
            _store = new PodcastPushStore(storePath, _logger);
            _requestTimeout = requestTimeout;
        }

        /// <inheritdoc />
        public bool IsAvailable => Sender() is not null;

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        /// <summary>
        /// A device token as the registry keeps it: lower-case hexadecimal of a usable length, or null when it is not one.
        /// </summary>
        /// <param name="token">The token as the app sent it.</param>
        /// <returns>The token, or null.</returns>
        public static string? NormalToken(string? token)
        {
            var trimmed = (token ?? string.Empty).Trim();
            return trimmed.Length is >= 16 and <= 400 && trimmed.Length % 2 == 0 && trimmed.All(char.IsAsciiHexDigit)
                ? trimmed.ToLowerInvariant()
                : null;
        }

        /// <inheritdoc />
        public void ForgetShow(Guid podcastId)
        {
            if (_store.ForgetShow(podcastId) is var forgotten and > 0)
            {
                _logger.LogInformation("{Count} listener choice(s) about podcast {Podcast} forgotten: it was removed", forgotten, podcastId.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        /// <inheritdoc />
        public void RegisterDevice(Guid userId, string token, string environment, string? deviceName)
        {
            var normal = NormalToken(token) ?? throw new ArgumentException("The token must be hexadecimal, 16 to 400 digits.", nameof(token));
            var place = (environment ?? string.Empty).Trim().ToLowerInvariant();
            if (place is not ("production" or "sandbox"))
            {
                throw new ArgumentException("The environment must be production or sandbox.", nameof(environment));
            }

            var name = new string((deviceName ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (name.Length > 100)
            {
                name = name[..100];
            }

            var before = _store.Register(userId, normal, place, name, Now);
            _logger.LogInformation(
                "Device {Token} ({Environment}) registered for new-episode notifications by user {User}{Moved}",
                ApnsClient.Tail(normal),
                place,
                userId.ToString("N", System.Globalization.CultureInfo.InvariantCulture),
                before is { } earlier ? ", moved from user " + earlier.ToString("N", System.Globalization.CultureInfo.InvariantCulture) : string.Empty);
        }

        /// <inheritdoc />
        public void RemoveDevice(Guid userId, string token)
        {
            if (NormalToken(token) is { } normal && _store.Remove(userId, normal))
            {
                _logger.LogInformation("Device {Token} no longer told about new episodes: its user signed out", ApnsClient.Tail(normal));
            }
        }

        /// <inheritdoc />
        public bool IsNotifying(Guid userId, Guid podcastId) => _store.IsNotifying(userId, podcastId);

        /// <inheritdoc />
        public IReadOnlyList<Guid> ShowsOf(Guid userId) => _store.ShowsOf(userId);

        /// <inheritdoc />
        public void SetNotifying(Guid userId, Guid podcastId, bool notify)
        {
            _store.SetNotifying(userId, podcastId, notify, Now);

            // Choices of users no longer on the server go. A show's go when it is removed
            // (ForgetShow), never because the library could not find it for a moment.
            _store.Prune(UserExists(), null, Now);
        }

        /// <inheritdoc />
        public async Task<PodcastPushTestResult> SendTestAsync(Guid userId, CancellationToken cancellationToken)
        {
            var result = new PodcastPushTestResult();
            var devices = _store.DevicesOf(userId);
            var sender = Sender();
            result.SetUp = sender is not null;
            if (sender is null)
            {
                // Said rather than counted as failures alone: this test is how the key is proved.
                result.Problem = _problem;
                result.Failed = devices.Count;
                return result;
            }

            var payload = PodcastPushPlan.TestPayload(_appHost.SystemId);
            var failures = new List<string>();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(LongestTest);
            foreach (var device in devices)
            {
                if (limit.IsCancellationRequested)
                {
                    result.Failed++;
                    failures.Add(ApnsClient.Tail(device.Token) + ": not tried, the test ran out of time");
                    continue;
                }

                var sent = await SendAsync(sender, device, payload, limit.Token).ConfigureAwait(false);
                switch (sent.Outcome)
                {
                    case ApnsOutcome.Sent:
                        result.Sent++;
                        break;
                    case ApnsOutcome.Dropped:
                        result.Dropped++;
                        failures.Add(ApnsClient.Tail(device.Token) + ": dropped, " + Said(sent));
                        break;
                    default:
                        result.Failed++;
                        failures.Add(ApnsClient.Tail(device.Token) + ": " + Said(sent));
                        break;
                }
            }

            result.Failures = failures.ToArray();
            _logger.LogInformation("Test notification for user {User}: sent {Sent}, failed {Failed}, dropped {Dropped}", userId.ToString("N", System.Globalization.CultureInfo.InvariantCulture), result.Sent, result.Failed, result.Dropped);
            return result;
        }

        /// <inheritdoc />
        public async Task<PushNoticeResult?> NotifyUserAsync(Guid userId, PushNotice notice, CancellationToken cancellationToken)
        {
            if (PodcastPushPlan.NoticeProblem(notice) is { } problem)
            {
                throw new ArgumentException(problem, nameof(notice));
            }

            return await DeliverAsync(userId, () => PodcastPushPlan.NoticePayload(notice, _appHost.SystemId), "Notice (" + notice.Kind + ")", cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<PushNoticeResult?> SendItemNoticeAsync(Guid userId, ItemNotice notice, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(notice);

            return await DeliverAsync(userId, () => PodcastPushPlan.ItemPayload(notice, _appHost.SystemId), "Library notice (" + notice.ThreadId + ")", cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> SendConversionNoticeAsync(Guid userId, string token, ConversionNotice notice, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(notice);

            // Only a device this user registered is woken, so a request can never make the server push to somebody else's phone.
            var normal = NormalToken(token);
            var user = normal is null || userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId);
            if (normal is null || user is null || user.HasPermission(PermissionKind.IsDisabled))
            {
                return false;
            }

            PodcastPushDevice? device;
            try
            {
                device = _store.DevicesOf(userId).FirstOrDefault(candidate => candidate.Token == normal);
            }
            catch (PodcastPushUnavailableException)
            {
                // The store has said why, once.
                return false;
            }

            var sender = Sender();
            if (device is null || sender is null)
            {
                _logger.LogInformation("Smaller copy {Conversion} is {State}; device {Token} of user {User} is not told: {Why}", notice.ConversionId.ToString("N", System.Globalization.CultureInfo.InvariantCulture), notice.State, ApnsClient.Tail(normal), userId.ToString("N", System.Globalization.CultureInfo.InvariantCulture), device is null ? "it is not registered to that user" : "notifications are not set up");
                return false;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(LongestNotice);
            var sent = await SendAsync(sender, device, PodcastPushPlan.ConversionPayload(notice, _appHost.SystemId), true, limit.Token).ConfigureAwait(false);
            _logger.LogInformation("Smaller copy {Conversion} is {State}: silent notification to device {Token} {Outcome}", notice.ConversionId.ToString("N", System.Globalization.CultureInfo.InvariantCulture), notice.State, ApnsClient.Tail(normal), sent.Outcome);
            return sent.Outcome == ApnsOutcome.Sent;
        }

        /// <summary>
        /// Puts one notification on each of a user's devices, within <see cref="LongestNotice"/>.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="payloadFor">Makes the notification's JSON, once there is somewhere to send it.</param>
        /// <param name="what">What the notification is, for the log.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>How many were sent, failed and dropped; null when there is no such user.</returns>
        private async Task<PushNoticeResult?> DeliverAsync(Guid userId, Func<string> payloadFor, string what, CancellationToken cancellationToken)
        {
            // The real user manager throws on an empty id rather than answering null.
            var user = userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId);
            if (user is null)
            {
                return null;
            }

            var result = new PushNoticeResult();
            if (user.HasPermission(PermissionKind.IsDisabled))
            {
                // Nothing on an account that is switched off: it cannot even sign in to stop it.
                return result;
            }

            var devices = _store.DevicesOf(userId);
            var sender = Sender();
            if (sender is null)
            {
                result.Failed = devices.Count;
                return result;
            }

            var payload = payloadFor();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(LongestNotice);
            foreach (var device in devices)
            {
                if (limit.IsCancellationRequested)
                {
                    result.Failed++;
                    continue;
                }

                switch ((await SendAsync(sender, device, payload, limit.Token).ConfigureAwait(false)).Outcome)
                {
                    case ApnsOutcome.Sent:
                        result.Sent++;
                        break;
                    case ApnsOutcome.Dropped:
                        result.Dropped++;
                        break;
                    default:
                        result.Failed++;
                        break;
                }
            }

            _logger.LogInformation(
                "{What} for user {User}: sent {Sent}, failed {Failed}, dropped {Dropped}",
                what,
                userId.ToString("N", System.Globalization.CultureInfo.InvariantCulture),
                result.Sent,
                result.Failed,
                result.Dropped);
            return result;
        }

        /// <inheritdoc />
        public async Task AnnounceAsync(Podcast podcast, IReadOnlyList<PodcastNewEpisode> episodes, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(podcast);
            ArgumentNullException.ThrowIfNull(episodes);

            if (episodes.Count == 0)
            {
                return;
            }

            // Somebody no longer on the server is told nothing, and forgotten.
            IReadOnlyList<Guid> listeners;
            try
            {
                _store.Prune(UserExists(), null, Now);
                listeners = _store.Listeners(podcast.Id);
            }
            catch (PodcastPushUnavailableException)
            {
                // The store has said why, once; nothing is sent until it can be read.
                return;
            }

            if (listeners.Count == 0)
            {
                _logger.LogDebug("{Podcast}: {Count} new episode(s), and nobody asked to be told", podcast.Name, episodes.Count);
                return;
            }

            var sender = Sender();
            if (sender is null)
            {
                _logger.LogInformation("{Podcast}: {Listeners} listener(s) asked to be told about new episodes, but notifications are not set up", podcast.Name, listeners.Count);
                return;
            }

            var payload = PodcastPushPlan.Payload(podcast.Name, podcast.Id, episodes, _appHost.SystemId);
            int told = 0, sent = 0, failed = 0, dropped = 0;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(LongestAnnouncement);
            try
            {
                foreach (var userId in listeners)
                {
                    var user = _userManager.GetUserById(userId);
                    if (user is null || user.HasPermission(PermissionKind.IsDisabled) || _libraryManager.GetItemById<Podcast>(podcast.Id, user) is null)
                    {
                        // Told only about what they can see, and nothing at all on an
                        // account that is switched off: it cannot even sign in to stop it.
                        continue;
                    }

                    IReadOnlyList<PodcastPushDevice> devices;
                    try
                    {
                        devices = _store.DevicesOf(userId);
                    }
                    catch (PodcastPushUnavailableException)
                    {
                        // The store has said why, once; the next listener is tried all the same.
                        failed++;
                        continue;
                    }

                    told++;
                    foreach (var device in devices)
                    {
                        switch ((await SendAsync(sender, device, payload, limit.Token).ConfigureAwait(false)).Outcome)
                        {
                            case ApnsOutcome.Sent:
                                sent++;
                                break;
                            case ApnsOutcome.Dropped:
                                dropped++;
                                break;
                            default:
                                failed++;
                                break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("{Podcast}: telling listeners about new episodes took over {Seconds} s; the rest are not told this time", podcast.Name, LongestAnnouncement.TotalSeconds);
            }

            _logger.LogInformation(
                "{Podcast}: told {Users} listener(s) about {Count} new episode(s): sent {Sent}, failed {Failed}, dropped {Dropped}",
                podcast.Name,
                told,
                episodes.Count,
                sent,
                failed,
                dropped);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _token?.Dispose();
        }

        /// <summary>
        /// Apple's answer counted as a failure rather than a drop: the device it was about is still registered.
        /// </summary>
        /// <param name="result">Apple's answer.</param>
        /// <returns>The same answer, as a failure.</returns>
        private static ApnsResult Kept(ApnsResult result) => new(ApnsOutcome.Failed, result.Status, result.Reason, result.InvalidSince);

        private static string Said(ApnsResult result)
        {
            return result.Status is { } status
                ? status.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + (result.Reason ?? string.Empty)
                : result.Reason ?? "no answer";
        }

        private Task<ApnsResult> SendAsync(ApnsClient sender, PodcastPushDevice device, string payload, CancellationToken cancellationToken)
        {
            return SendAsync(sender, device, payload, false, cancellationToken);
        }

        private async Task<ApnsResult> SendAsync(ApnsClient sender, PodcastPushDevice device, string payload, bool background, CancellationToken cancellationToken)
        {
            var result = await sender.SendAsync(device.Token, device.Environment, payload, background, cancellationToken).ConfigureAwait(false);
            if (result.Outcome == ApnsOutcome.Dropped && result.Reason == "BadDeviceToken")
            {
                // Apple says BadDeviceToken for a dead token and for one sent to the wrong one
                // of its two services alike (a build from Xcode that registered as production),
                // so the other is tried once before the device is dropped (review 2026-10-29).
                var other = device.Environment == "production" ? "sandbox" : "production";
                var there = await sender.SendAsync(device.Token, other, payload, background, cancellationToken).ConfigureAwait(false);
                if (there.Outcome == ApnsOutcome.Sent)
                {
                    if (Recorded(device, () => _store.Move(device.Token, other, device.LastSeenAt)))
                    {
                        _logger.LogInformation("Device {Token} is reached through Apple's {Environment} service, not the one it registered with; kept there", ApnsClient.Tail(device.Token), other);
                    }

                    return there;
                }

                // Not taken there either, and its answer decides: no answer there keeps the device to be
                // tried again, and a 410 there says when the token went, which the drop must weigh.
                result = there;
            }

            switch (result.Outcome)
            {
                case ApnsOutcome.Dropped when result.InvalidSince is { } since && device.LastSeenAt > since:
                    // Apple's 410 says when the token stopped being good; a device that registered
                    // after that has it again, and is kept (Apple's own advice).
                    _logger.LogInformation("Device {Token} kept: Apple answered {Status} {Reason}, but it registered again after that", ApnsClient.Tail(device.Token), result.Status, result.Reason);
                    return Kept(result);
                case ApnsOutcome.Dropped:
                    if (!Recorded(device, () => _store.Drop(device.Token, device.LastSeenAt)))
                    {
                        // Registered again while the answer was on its way, already gone, or not
                        // saved: whichever, not dropped by this answer, so not counted as dropped.
                        _logger.LogInformation("Device {Token} not dropped: Apple answered {Status} {Reason}, but it registered again since or is gone already", ApnsClient.Tail(device.Token), result.Status, result.Reason);
                        return Kept(result);
                    }

                    _logger.LogInformation("Device {Token} dropped: Apple answered {Status} {Reason}", ApnsClient.Tail(device.Token), result.Status, result.Reason);
                    break;
                case ApnsOutcome.Failed:
                    _logger.LogWarning("A notification to device {Token} failed: {Status} {Reason}", ApnsClient.Tail(device.Token), result.Status, result.Reason);
                    break;
            }

            return result;
        }

        /// <summary>
        /// Records what Apple's answer means for a device, without ever stopping the sending: a store that cannot be saved
        /// leaves the device as it was, to be tried again next time, and the next device is sent to all the same
        /// (review 2026-10-29).
        /// </summary>
        /// <param name="device">The device, as the sending knew it.</param>
        /// <param name="change">The change to the store.</param>
        /// <returns>True when the store changed.</returns>
        private bool Recorded(PodcastPushDevice device, Func<bool> change)
        {
            try
            {
                return change();
            }
            catch (PodcastPushUnavailableException ex)
            {
                _logger.LogWarning("What Apple answered about device {Token} could not be recorded ({Problem}); it is tried again next time", ApnsClient.Tail(device.Token), ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Whether a user is still on the server, each looked up once however often asked; an empty id never is.
        /// </summary>
        private Func<Guid, bool> UserExists()
        {
            var known = new Dictionary<Guid, bool>();
            return userId =>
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
            };
        }

        /// <summary>
        /// The sender, once the key has been read; null when notifications are not set up. A key that could not be
        /// read is tried again after <see cref="KeyRetry"/>, so mending its mount needs no restart.
        /// </summary>
        private ApnsClient? Sender()
        {
            lock (_senderLock)
            {
                if (_sender is not null)
                {
                    return _sender;
                }

                if (_settings.Problem is { } problem)
                {
                    if (_problem is null)
                    {
                        _problem = problem;
                        _logger.LogInformation("New-episode notifications are not set up: {Problem}", problem);
                    }

                    return null;
                }

                if (_keyFailedAt is { } failedAt && Now - failedAt < KeyRetry)
                {
                    return null;
                }

                try
                {
                    _token = ApnsToken.FromPem(File.ReadAllText(_settings.KeyPath!), _settings.KeyId!, _settings.TeamId!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // The message names the file, never what is in it.
                    _keyFailedAt = Now;
                    _problem = "the key at " + _settings.KeyPath + " could not be read (" + ex.GetType().Name + ")";
                    _logger.LogWarning("New-episode notifications are not set up: {Problem}", _problem);
                    return null;
                }

                _keyFailedAt = null;
                _problem = null;
                if (_settings.TestEndpoint is { } stand)
                {
                    _logger.LogWarning("New-episode notifications go to the test endpoint {Endpoint}, not to Apple", stand);
                }

                _sender = new ApnsClient(_httpClientFactory, _settings, _token, _time, _loggerFactory.CreateLogger<ApnsClient>(), _requestTimeout);
                return _sender;
            }
        }
    }
}

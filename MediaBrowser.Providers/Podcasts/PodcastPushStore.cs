using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using MediaBrowser.Controller.Podcasts;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// The devices that can be told about new episodes and who wants to hear about which show, kept on disk and kept small.
    /// </summary>
    /// <remarks>
    /// One entry per push token, so a phone that changes hands (one person signs
    /// out, another signs in) belongs to whoever registered it last. Bounded: at
    /// most <see cref="MostDevicesPerUser"/> devices a user and <see cref="MostDevices"/>
    /// in all (the longest unseen go first), none unseen for <see cref="LongestUnseen"/>
    /// (the app registers at every launch), at most <see cref="MostShowsPerUser"/>
    /// shows a user; devices and shows of users no longer on the server, and shows no
    /// longer in the library, are dropped when they are next looked at.
    /// </remarks>
    public sealed class PodcastPushStore
    {
        /// <summary>
        /// The file the store is saved in, in the server's configuration folder.
        /// </summary>
        public const string FileName = "podcastpush.xml";

        /// <summary>
        /// The most devices one user keeps registered.
        /// </summary>
        public const int MostDevicesPerUser = 10;

        /// <summary>
        /// The most devices the server keeps registered.
        /// </summary>
        public const int MostDevices = 200;

        /// <summary>
        /// The most shows one user can ask to be told about.
        /// </summary>
        public const int MostShowsPerUser = 500;

        /// <summary>
        /// How long a device that has not registered again is kept.
        /// </summary>
        public static readonly TimeSpan LongestUnseen = TimeSpan.FromDays(180);

        private static readonly XmlSerializer _serializer = new(typeof(PodcastPushState));

        private readonly string _path;
        private readonly ILogger _logger;
        private readonly object _lock = new();
        private PodcastPushState? _state;
        private bool _saidUnreadable;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastPushStore"/> class.
        /// </summary>
        /// <param name="path">The file the store is kept in.</param>
        /// <param name="logger">The logger.</param>
        public PodcastPushStore(string path, ILogger logger)
        {
            _path = path;
            _logger = logger;
        }

        /// <summary>
        /// Registers a device under a user, or refreshes it; a token another user held moves to this one.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="token">The push token, already checked and in lower case.</param>
        /// <param name="environment">"production" or "sandbox", already checked.</param>
        /// <param name="deviceName">What the device calls itself.</param>
        /// <param name="now">The moment it registered.</param>
        /// <returns>The user who held the token before, when it was somebody else; otherwise null.</returns>
        public Guid? Register(Guid userId, string token, string environment, string deviceName, DateTime now)
        {
            lock (_lock)
            {
                var state = Load();
                var earlier = state.Devices.FirstOrDefault(device => string.Equals(device.Token, token, StringComparison.Ordinal));
                var devices = state.Devices.Where(device => !ReferenceEquals(device, earlier)).ToList();
                devices.Add(new PodcastPushDevice
                {
                    Token = token,
                    Environment = environment,
                    DeviceName = deviceName,
                    UserId = userId,
                    RegisteredAt = earlier is not null && earlier.UserId.Equals(userId) ? earlier.RegisteredAt : now,
                    LastSeenAt = now,
                });
                state.Devices = Bound(devices, now);
                Save(state);
                return earlier is not null && !earlier.UserId.Equals(userId) ? earlier.UserId : null;
            }
        }

        /// <summary>
        /// Forgets a user's device; a token somebody else holds is left alone.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="token">The push token, in lower case.</param>
        /// <returns>True when a device was forgotten.</returns>
        public bool Remove(Guid userId, string token)
        {
            lock (_lock)
            {
                var state = Load();
                var kept = state.Devices.Where(device => !(device.UserId.Equals(userId) && string.Equals(device.Token, token, StringComparison.Ordinal))).ToArray();
                if (kept.Length == state.Devices.Length)
                {
                    return false;
                }

                state.Devices = kept;
                Save(state);
                return true;
            }
        }

        /// <summary>
        /// Moves a device to Apple's other push service: Apple refused its token where it registered and took it there.
        /// </summary>
        /// <param name="token">The push token.</param>
        /// <param name="environment">Where it was taken: "production" or "sandbox".</param>
        /// <param name="seenBy">When the device had last registered, as the sending knew it. A device that registered again
        /// since then said where it is itself, and is left as it said.</param>
        /// <returns>True when a device was moved.</returns>
        public bool Move(string token, string environment, DateTime seenBy)
        {
            lock (_lock)
            {
                var state = Load();
                var device = state.Devices.FirstOrDefault(found => string.Equals(found.Token, token, StringComparison.Ordinal));
                if (device is null || device.LastSeenAt > seenBy || string.Equals(device.Environment, environment, StringComparison.Ordinal))
                {
                    return false;
                }

                device.Environment = environment;
                Save(state);
                return true;
            }
        }

        /// <summary>
        /// Forgets who wanted to hear about a show: it was removed from the library. Adding it again starts with nobody told.
        /// </summary>
        /// <param name="podcastId">The show's library item.</param>
        /// <returns>How many choices were forgotten.</returns>
        public int ForgetShow(Guid podcastId)
        {
            lock (_lock)
            {
                var state = Load();
                var kept = state.Shows.Where(show => !show.PodcastId.Equals(podcastId)).ToArray();
                var forgotten = state.Shows.Length - kept.Length;
                if (forgotten > 0)
                {
                    state.Shows = kept;
                    Save(state);
                }

                return forgotten;
            }
        }

        /// <summary>
        /// Forgets a device whoever holds it: Apple said its token is no longer good.
        /// </summary>
        /// <remarks>
        /// Only the registration Apple's answer was about. A device that registered
        /// again while the answer was on its way is a newer registration, perhaps
        /// another account's or the other service's, and is kept (review 2026-10-29).
        /// </remarks>
        /// <param name="token">The push token.</param>
        /// <param name="seenBy">When the device had last registered, as the sending knew it.</param>
        /// <returns>True when a device was forgotten.</returns>
        public bool Drop(string token, DateTime seenBy)
        {
            lock (_lock)
            {
                var state = Load();
                var kept = state.Devices.Where(device => !(string.Equals(device.Token, token, StringComparison.Ordinal) && device.LastSeenAt <= seenBy)).ToArray();
                if (kept.Length == state.Devices.Length)
                {
                    return false;
                }

                state.Devices = kept;
                Save(state);
                return true;
            }
        }

        /// <summary>
        /// A user's devices, most recently seen first.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <returns>Copies of the devices.</returns>
        public IReadOnlyList<PodcastPushDevice> DevicesOf(Guid userId)
        {
            lock (_lock)
            {
                return Load().Devices
                    .Where(device => device.UserId.Equals(userId))
                    .OrderByDescending(device => device.LastSeenAt)
                    .Select(Copy)
                    .ToList();
            }
        }

        /// <summary>
        /// Whether a user asked to be told about a show.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="podcastId">The podcast.</param>
        /// <returns>True when they did.</returns>
        public bool IsNotifying(Guid userId, Guid podcastId)
        {
            lock (_lock)
            {
                return Load().Shows.Any(show => show.UserId.Equals(userId) && show.PodcastId.Equals(podcastId));
            }
        }

        /// <summary>
        /// The shows a user asked to be told about.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <returns>The podcasts, each once.</returns>
        public IReadOnlyList<Guid> ShowsOf(Guid userId)
        {
            lock (_lock)
            {
                return Load().Shows
                    .Where(show => show.UserId.Equals(userId))
                    .Select(show => show.PodcastId)
                    .Distinct()
                    .ToList();
            }
        }

        /// <summary>
        /// Sets whether a user is told about a show.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="podcastId">The podcast.</param>
        /// <param name="notify">True to be told.</param>
        /// <param name="now">The moment it was set.</param>
        public void SetNotifying(Guid userId, Guid podcastId, bool notify, DateTime now)
        {
            lock (_lock)
            {
                var state = Load();
                var others = state.Shows.Where(show => !(show.UserId.Equals(userId) && show.PodcastId.Equals(podcastId))).ToList();
                var had = others.Count != state.Shows.Length;
                if (notify == had)
                {
                    return;
                }

                if (notify)
                {
                    others.Add(new PodcastPushShow { UserId = userId, PodcastId = podcastId, Since = now });

                    // A user's oldest wishes go first past the bound.
                    var theirs = others.Where(show => show.UserId.Equals(userId)).OrderByDescending(show => show.Since).Skip(MostShowsPerUser).ToHashSet();
                    others.RemoveAll(theirs.Contains);
                }

                state.Shows = others.ToArray();
                Save(state);
            }
        }

        /// <summary>
        /// The users who asked to be told about a show.
        /// </summary>
        /// <param name="podcastId">The podcast.</param>
        /// <returns>The users.</returns>
        public IReadOnlyList<Guid> Listeners(Guid podcastId)
        {
            lock (_lock)
            {
                return Load().Shows.Where(show => show.PodcastId.Equals(podcastId)).Select(show => show.UserId).Distinct().ToList();
            }
        }

        /// <summary>
        /// Drops what belongs to users no longer on the server and shows no longer in the library.
        /// </summary>
        /// <param name="userExists">Whether a user is still on the server.</param>
        /// <param name="podcastExists">Whether a podcast is still in the library; null to leave shows alone.</param>
        /// <param name="now">The moment it is done.</param>
        /// <returns>How many devices and shows were dropped.</returns>
        public int Prune(Func<Guid, bool> userExists, Func<Guid, bool>? podcastExists, DateTime now)
        {
            ArgumentNullException.ThrowIfNull(userExists);

            lock (_lock)
            {
                var state = Load();
                var devices = Bound(state.Devices.Where(device => userExists(device.UserId)).ToList(), now);
                var shows = state.Shows.Where(show => userExists(show.UserId) && (podcastExists is null || podcastExists(show.PodcastId))).ToArray();
                var dropped = state.Devices.Length - devices.Length + state.Shows.Length - shows.Length;
                if (dropped > 0)
                {
                    state.Devices = devices;
                    state.Shows = shows;
                    Save(state);
                }

                return dropped;
            }
        }

        private static PodcastPushDevice Copy(PodcastPushDevice device) => new()
        {
            Token = device.Token,
            Environment = device.Environment,
            DeviceName = device.DeviceName,
            UserId = device.UserId,
            RegisteredAt = device.RegisteredAt,
            LastSeenAt = device.LastSeenAt,
        };

        private static PodcastPushDevice[] Bound(IReadOnlyList<PodcastPushDevice> devices, DateTime now)
        {
            var seen = devices
                .Where(device => !string.IsNullOrEmpty(device.Token) && now - device.LastSeenAt <= LongestUnseen)
                .OrderByDescending(device => device.LastSeenAt)
                .ToList();
            var perUser = seen
                .GroupBy(device => device.UserId)
                .SelectMany(group => group.Take(MostDevicesPerUser))
                .ToHashSet();
            return seen.Where(perUser.Contains).Take(MostDevices).ToArray();
        }

        private PodcastPushState Load()
        {
            if (_state is not null)
            {
                return _state;
            }

            if (!File.Exists(_path))
            {
                _state = new PodcastPushState();
                return _state;
            }

            try
            {
                using var reader = XmlReader.Create(_path);
                var read = (PodcastPushState?)_serializer.Deserialize(reader) ?? new PodcastPushState();
                read.Devices ??= Array.Empty<PodcastPushDevice>();
                read.Shows ??= Array.Empty<PodcastPushShow>();
                if (_saidUnreadable)
                {
                    _logger.LogInformation("The new-episode notification settings in {Path} can be read again", _path);
                    _saidUnreadable = false;
                }

                _state = read;
                return _state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or XmlException)
            {
                // Never started empty over it: the next save would put every user's devices and
                // choices out of reach for good (review 2026-10-29). Left exactly as it is, read
                // again next time, and nothing is saved or sent until it can be.
                if (!_saidUnreadable)
                {
                    _logger.LogError(ex, "The new-episode notification settings in {Path} cannot be read; nothing is saved or sent until they can", _path);
                    _saidUnreadable = true;
                }

                throw new PodcastPushUnavailableException("The notification settings on the server cannot be read. Try again later.", ex);
            }
        }

        private void Save(PodcastPushState state)
        {
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var temporary = _path + ".saving";
            try
            {
                // Made private from the start, never opened up first: device tokens and who
                // listens to what are the server's own business.
                File.Delete(temporary);
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using (var stream = new FileStream(temporary, options))
                using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true }))
                {
                    _serializer.Serialize(writer, state);
                }

                File.Move(temporary, _path, overwrite: true);
                _state = state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // What is in memory may be ahead of the file now: read the file again next time.
                _state = null;
                throw new PodcastPushUnavailableException("The notification settings on the server could not be saved. Try again later.", ex);
            }
        }
    }
}

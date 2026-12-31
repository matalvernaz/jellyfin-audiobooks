using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.LibraryNotices;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// Who asked to be told what about the library, kept on disk in a file of its own (librarypush.xml).
    /// </summary>
    /// <remarks>
    /// A user with every switch off, and every episode on its own not chosen, has no entry. Users no longer on the
    /// server are dropped when they are next looked at. A file that cannot be read is left exactly as it is and read again next time; until then nothing is changed
    /// or sent, because starting empty over it would put everyone's choices out of reach for good (the same rule as
    /// the podcast switches, review 2026-10-29).
    /// </remarks>
    public sealed class LibraryPushStore
    {
        /// <summary>
        /// The file the switches are kept in, in the server's configuration folder.
        /// </summary>
        public const string FileName = "librarypush.xml";

        private static readonly XmlSerializer _serializer = new(typeof(LibraryPushState));

        private readonly string _path;
        private readonly ILogger _logger;
        private readonly object _lock = new();
        private LibraryPushState? _state;
        private bool _saidUnreadable;

        /// <summary>
        /// Initializes a new instance of the <see cref="LibraryPushStore"/> class.
        /// </summary>
        /// <param name="path">The file the switches are kept in.</param>
        /// <param name="logger">The logger.</param>
        public LibraryPushStore(string path, ILogger logger)
        {
            _path = path;
            _logger = logger;
        }

        /// <summary>
        /// A user's switches; all off for a user with no entry.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <returns>The switches.</returns>
        public LibraryPushSwitches SwitchesOf(Guid userId)
        {
            lock (_lock)
            {
                var entry = Load().Users.FirstOrDefault(user => user.UserId.Equals(userId));
                return new LibraryPushSwitches
                {
                    Episodes = entry?.Episodes ?? false,
                    EachEpisode = entry?.EachEpisode ?? false,
                    Films = entry?.Films ?? false,
                    Shows = entry?.Shows ?? false,
                    Books = entry?.Books ?? false,
                    Described = entry?.Described ?? false,
                };
            }
        }

        /// <summary>
        /// Changes the switches a change names; the others keep their values. A user left with nothing worth keeping loses their entry.
        /// </summary>
        /// <param name="userId">The user.</param>
        /// <param name="change">The switches to change.</param>
        /// <param name="now">The moment of the change.</param>
        public void Change(Guid userId, LibraryPushSwitchesUpdate change, DateTime now)
        {
            ArgumentNullException.ThrowIfNull(change);

            lock (_lock)
            {
                var state = Load();
                var before = state.Users.FirstOrDefault(user => user.UserId.Equals(userId));
                var after = new LibraryPushUser
                {
                    UserId = userId,
                    Episodes = change.Episodes ?? before?.Episodes ?? false,
                    EachEpisode = change.EachEpisode ?? before?.EachEpisode ?? false,
                    Films = change.Films ?? before?.Films ?? false,
                    Shows = change.Shows ?? before?.Shows ?? false,
                    Books = change.Books ?? before?.Books ?? false,
                    Described = change.Described ?? before?.Described ?? false,
                    ChangedAt = now,
                };

                if (Same(before, after))
                {
                    return;
                }

                var others = state.Users.Where(user => !user.UserId.Equals(userId)).ToList();
                if (after.Kept)
                {
                    others.Add(after);
                }

                Save(new LibraryPushState { Users = others.ToArray() });
            }
        }

        /// <summary>
        /// Everyone with at least one switch on.
        /// </summary>
        /// <returns>Copies of their entries.</returns>
        public IReadOnlyList<LibraryPushUser> Everyone()
        {
            lock (_lock)
            {
                return Load().Users.Where(user => user.AnyOn).Select(Copy).ToList();
            }
        }

        /// <summary>
        /// Drops the switches of users no longer on the server.
        /// </summary>
        /// <param name="userExists">Whether a user is still on the server.</param>
        /// <returns>How many entries were dropped.</returns>
        public int Prune(Func<Guid, bool> userExists)
        {
            ArgumentNullException.ThrowIfNull(userExists);

            lock (_lock)
            {
                var state = Load();
                var kept = state.Users.Where(user => userExists(user.UserId)).ToArray();
                var dropped = state.Users.Length - kept.Length;
                if (dropped > 0)
                {
                    Save(new LibraryPushState { Users = kept });
                }

                return dropped;
            }
        }

        /// <summary>
        /// Whether a change leaves a user's switches as they were: nothing to write.
        /// </summary>
        private static bool Same(LibraryPushUser? before, LibraryPushUser after)
        {
            if (before is null)
            {
                return !after.Kept;
            }

            return before.Episodes == after.Episodes
                && before.EachEpisode == after.EachEpisode
                && before.Films == after.Films
                && before.Shows == after.Shows
                && before.Books == after.Books
                && before.Described == after.Described;
        }

        private static LibraryPushUser Copy(LibraryPushUser user) => new()
        {
            UserId = user.UserId,
            Episodes = user.Episodes,
            EachEpisode = user.EachEpisode,
            Films = user.Films,
            Shows = user.Shows,
            Books = user.Books,
            Described = user.Described,
            ChangedAt = user.ChangedAt,
        };

        private LibraryPushState Load()
        {
            if (_state is not null)
            {
                return _state;
            }

            if (!File.Exists(_path))
            {
                _state = new LibraryPushState();
                return _state;
            }

            try
            {
                using var reader = XmlReader.Create(_path);
                var read = (LibraryPushState?)_serializer.Deserialize(reader) ?? new LibraryPushState();
                read.Users ??= Array.Empty<LibraryPushUser>();
                if (_saidUnreadable)
                {
                    _logger.LogInformation("The library notification switches in {Path} can be read again", _path);
                    _saidUnreadable = false;
                }

                _state = read;
                return _state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or XmlException)
            {
                // Never started empty over it: left as it is, read again next time, and nothing is saved or sent until it can be.
                if (!_saidUnreadable)
                {
                    _logger.LogError(ex, "The library notification switches in {Path} cannot be read; nothing is saved or sent until they can", _path);
                    _saidUnreadable = true;
                }

                throw new PodcastPushUnavailableException("The notification settings on the server cannot be read. Try again later.", ex);
            }
        }

        private void Save(LibraryPushState state)
        {
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var temporary = _path + ".saving";
            try
            {
                // Made private from the start, never opened up first: who wants to hear about what is nobody else's business.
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

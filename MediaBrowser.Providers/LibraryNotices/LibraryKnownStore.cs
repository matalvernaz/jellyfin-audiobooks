using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// Everything the library has had, as lines (<see cref="LibraryNoticeKeys"/>), kept on disk so that what comes back is
    /// never news: an upgraded file, a re-scan, a rebuilt library.
    /// </summary>
    /// <remarks>
    /// It only grows: something removed and added again later is not new to the library. All of it can be had again
    /// from the library itself, so a file that cannot be read is put aside (renamed, never deleted) and the record begins
    /// again from what the library holds now, silently. Written whole to a new file that then takes the old one's
    /// place, so a stop part way through a write never leaves half a record.
    /// </remarks>
    public sealed class LibraryKnownStore
    {
        /// <summary>
        /// The file the record is kept in, in the server's data folder.
        /// </summary>
        public const string FileName = "libraryknown.txt";

        private readonly string _path;
        private readonly ILogger _logger;
        private readonly object _lock = new();
        private HashSet<string>? _known;
        private bool _unsaved;

        /// <summary>
        /// Initializes a new instance of the <see cref="LibraryKnownStore"/> class.
        /// </summary>
        /// <param name="path">The file the record is kept in.</param>
        /// <param name="logger">The logger.</param>
        public LibraryKnownStore(string path, ILogger logger)
        {
            _path = path;
            _logger = logger;
        }

        /// <summary>
        /// Gets how many lines the record holds; none before it is read.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _known?.Count ?? 0;
                }
            }
        }

        /// <summary>
        /// Reads the record from its file, once; a file that cannot be read is put aside and the record begins empty.
        /// </summary>
        /// <returns>How many lines were read.</returns>
        /// <exception cref="IOException">The file can be neither read nor put aside.</exception>
        public int Load()
        {
            lock (_lock)
            {
                if (_known is not null)
                {
                    return _known.Count;
                }

                var known = new HashSet<string>(StringComparer.Ordinal);
                if (File.Exists(_path))
                {
                    try
                    {
                        foreach (var line in File.ReadLines(_path))
                        {
                            var trimmed = line.Trim();
                            if (trimmed.Length == 0)
                            {
                                continue;
                            }

                            if (!IsLine(trimmed))
                            {
                                throw new InvalidDataException("A line of the record is not one it writes.");
                            }

                            known.Add(trimmed);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        // Begun again from the library, which is where every line came from. The old file is kept
                        // beside it for a look, never deleted. (InvalidDataException is not an IOException.)
                        var aside = _path + ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                        File.Move(_path, aside);
                        _logger.LogWarning(ex, "The record of what the library has had could not be read; it was put aside as {Aside} and begins again from what the library holds now", aside);
                        known.Clear();
                    }
                }

                _known = known;
                _unsaved = false;
                return known.Count;
            }
        }

        /// <summary>
        /// Whether any of the lines is in the record.
        /// </summary>
        /// <param name="keys">The lines.</param>
        /// <returns>True when at least one is.</returns>
        public bool AnyKnown(IEnumerable<string> keys)
        {
            ArgumentNullException.ThrowIfNull(keys);

            lock (_lock)
            {
                var known = _known ?? throw new InvalidOperationException("The record has not been read.");
                return keys.Any(known.Contains);
            }
        }

        /// <summary>
        /// Adds lines to the record (in memory until <see cref="Save"/>).
        /// </summary>
        /// <param name="keys">The lines.</param>
        /// <returns>How many of them were not in it before.</returns>
        public int Note(IEnumerable<string> keys)
        {
            ArgumentNullException.ThrowIfNull(keys);

            lock (_lock)
            {
                var known = _known ?? throw new InvalidOperationException("The record has not been read.");
                var added = 0;
                foreach (var key in keys)
                {
                    if (known.Add(key))
                    {
                        added++;
                    }
                }

                _unsaved |= added > 0;
                return added;
            }
        }

        /// <summary>
        /// Whether a line is one the record writes: a show, an episode, a film or a book, with no control characters (a
        /// file cut short or written over by something else has those).
        /// </summary>
        private static bool IsLine(string line)
        {
            var shaped = line.StartsWith(LibraryNoticeKeys.ShowPrefix, StringComparison.Ordinal)
                || line.StartsWith(LibraryNoticeKeys.EpisodePrefix, StringComparison.Ordinal)
                || line.StartsWith(LibraryNoticeKeys.FilmPrefix, StringComparison.Ordinal)
                || line.StartsWith(LibraryNoticeKeys.BookPrefix, StringComparison.Ordinal);
            return shaped && !line.Any(char.IsControl);
        }

        /// <summary>
        /// Writes the record to its file when anything was added since it was last written.
        /// </summary>
        /// <exception cref="IOException">The file could not be written; the record in memory is kept and written next time.</exception>
        public void Save()
        {
            lock (_lock)
            {
                if (_known is null || !_unsaved)
                {
                    return;
                }

                var folder = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                // Sorted, so two records can be compared by eye or by diff.
                var temporary = _path + ".saving";
                File.WriteAllLines(temporary, _known.Order(StringComparer.Ordinal));
                File.Move(temporary, _path, overwrite: true);
                _unsaved = false;
            }
        }
    }
}

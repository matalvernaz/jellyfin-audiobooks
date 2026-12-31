#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Decides whether Audible's chapter list may replace the one a book has,
    /// and lays it onto the local timeline when it may.
    /// </summary>
    /// <remarks>
    /// Pure, like <see cref="AudnexusMatch"/>, and for the same reason: the
    /// judgement is the risk. Offsets from a different edition put every chapter
    /// in the wrong place, and for a listener navigating by ear that is worse
    /// than chapters named after files.
    /// </remarks>
    public static class AudnexusChapterOverlay
    {
        /// <summary>
        /// Whether the chapters a book already has are worth replacing.
        /// </summary>
        /// <param name="existing">The chapters the book carries now.</param>
        /// <param name="path">The book's first file.</param>
        /// <param name="additionalParts">The remaining files of a split book.</param>
        /// <returns><c>true</c> when the list is empty or padded with file names.</returns>
        /// <remarks>
        /// A part carrying no chapters of its own becomes one chapter named after
        /// its file, so a 48-part book reads as 48 rows of "Book - 12". One such
        /// name among real ones still marks the whole list: a replacement that is
        /// trusted at all is trusted whole, where mending only the padded rows
        /// would mix two editions' offsets in one timeline. A list whose names
        /// are all real came out of the files themselves, and the edition in
        /// hand beats the catalogue.
        /// </remarks>
        public static bool ShouldOverlay(IReadOnlyList<ChapterInfo> existing, string path, IReadOnlyList<string> additionalParts)
        {
            if (existing is not { Count: > 0 })
            {
                return true;
            }

            var fileNames = (additionalParts ?? Array.Empty<string>())
                .Append(path)
                .Where(p => !string.IsNullOrEmpty(p))
                .Select(System.IO.Path.GetFileNameWithoutExtension)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return existing.Any(c => c.Name is not null && fileNames.Contains(c.Name));
        }

        /// <summary>
        /// Lays Audible's chapters onto the local timeline.
        /// </summary>
        /// <param name="remote">The chapters as Audible publishes them.</param>
        /// <param name="localRunTimeTicks">The local recording's length, in ticks.</param>
        /// <returns>The mapped chapters, or an empty list when the editions disagree.</returns>
        /// <remarks>
        /// The agreement check runs against the chapter list's own extent rather
        /// than the catalogue's runtime field, because the extent is the timeline
        /// actually being laid down.
        /// </remarks>
        public static IReadOnlyList<ChapterInfo> Map(AudnexusChapters remote, long? localRunTimeTicks)
        {
            var source = remote?.Chapters;
            if (source is not { Count: > 0 })
            {
                return Array.Empty<ChapterInfo>();
            }

            var remoteMs = source.Max(c => c.StartOffsetMs + c.LengthMs);
            var remoteMinutes = (int)Math.Round(remoteMs / 60000.0);

            if (!AudnexusMatch.RuntimesAgree(localRunTimeTicks, remoteMinutes))
            {
                return Array.Empty<ChapterInfo>();
            }

            return source
                .OrderBy(c => c.StartOffsetMs)
                .Select((c, i) => new ChapterInfo
                {
                    Name = string.IsNullOrWhiteSpace(c.Title)
                        ? string.Format(CultureInfo.InvariantCulture, "Chapter {0}", i + 1)
                        : c.Title.Trim(),
                    StartPositionTicks = c.StartOffsetMs * TimeSpan.TicksPerMillisecond
                })
                .ToArray();
        }
    }
}

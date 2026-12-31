using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Names the chapters of a book whose files are its chapters from another edition's chapter list, by the shape of the two.
    /// </summary>
    /// <remarks>
    /// A split book whose files carry no chapter marks gets one chapter per file,
    /// named after the file ("The BFG-07"). When Audible sells the same edition,
    /// <see cref="AudnexusChapterOverlay"/> lays its chapters over the book, offsets
    /// and all. When it sells only another edition it cannot: The BFG here is David
    /// Walliams' 2014 recording, Audible's is Samantha Bond's, eight minutes longer
    /// (2026-10-08). The chapters are the same chapters, though, and a file that is
    /// a chapter runs about as long, against the rest, as the other edition's
    /// chapter does. So the files are lined up with a run of Audible's chapters,
    /// credits left out, and each file's length is compared with its chapter's:
    /// Audible's length over the file's, against the median of those ratios. Every
    /// file but the first and the last (which carry the credits and whatever the
    /// edition puts before and after) has to be within
    /// <see cref="LengthTolerance"/> of the median, at exactly one place in the list.
    /// Then each file's chapter takes its chapter's title, and nothing else: the
    /// file starts stay the offsets, because the other edition's offsets are wrong
    /// for this recording by definition. The run of chapters matched must also
    /// add up to the files' length within <see cref="RuntimeTolerance"/>.
    /// </remarks>
    public static partial class AudnexusChapterShape
    {
        /// <summary>
        /// How far a file's length ratio may stray from the median ratio: 15%, measured as |ratio / median - 1| with ratio = Audible's chapter length / the file's length.
        /// </summary>
        /// <remarks>
        /// The direction is not cosmetic. The BFG's files 8 and 9 sit at 13.1% and
        /// 14.0% this way and at 15.1% and 16.3% the other way up, which would refuse
        /// a book that is plainly the same 24 chapters (22 of its 24 files fit; the
        /// first and the last carry the credits). Tests hold both.
        /// </remarks>
        public const double LengthTolerance = 0.15;

        /// <summary>
        /// How far an edition's running time may be from this book's to be compared at all: 25%.
        /// </summary>
        /// <remarks>
        /// Also bounds the median ratio itself, which says how long the run of
        /// Audible's chapters is against the files; without it a book split into
        /// three long parts would line up with any three chapters, its one middle
        /// file always equal to its own median.
        /// </remarks>
        public const double RuntimeTolerance = 0.25;

        /// <summary>
        /// The fewest files a book may have for its files to be compared with chapters.
        /// </summary>
        public const int FewestFiles = 3;

        /// <summary>
        /// The per-file lengths of a book whose chapters are exactly one per file, each named after its file and starting where it starts.
        /// </summary>
        /// <param name="existing">The chapters the book has now.</param>
        /// <param name="path">The book's first file.</param>
        /// <param name="additionalParts">The book's other files, in order.</param>
        /// <param name="runTimeTicks">The whole book's length, in ticks.</param>
        /// <returns>Each file's length in ticks, or null when the book is not that shape: a file with chapters of its own, a chapter named otherwise, fewer than <see cref="FewestFiles"/> files, or a length that cannot be read.</returns>
        public static IReadOnlyList<long>? FileLengths(IReadOnlyList<ChapterInfo>? existing, string? path, IReadOnlyList<string>? additionalParts, long? runTimeTicks)
        {
            if (existing is null || string.IsNullOrEmpty(path) || runTimeTicks is not > 0)
            {
                return null;
            }

            var files = new List<string> { path };
            files.AddRange(additionalParts ?? Array.Empty<string>());
            if (files.Count < FewestFiles || existing.Count != files.Count)
            {
                return null;
            }

            var lengths = new long[files.Count];
            for (var i = 0; i < files.Count; i++)
            {
                var chapter = existing[i];
                if (chapter is null
                    || !string.Equals(chapter.Name, Path.GetFileNameWithoutExtension(files[i]), StringComparison.Ordinal)
                    || (i == 0 && chapter.StartPositionTicks != 0))
                {
                    return null;
                }

                var end = i + 1 < files.Count ? existing[i + 1].StartPositionTicks : runTimeTicks.Value;
                lengths[i] = end - chapter.StartPositionTicks;
                if (lengths[i] <= 0)
                {
                    return null;
                }
            }

            return lengths;
        }

        /// <summary>
        /// Whether a chapter title is the edition's credits rather than the book.
        /// </summary>
        /// <param name="title">The title.</param>
        /// <returns><c>true</c> for "Opening Credits", "End Credits" and the like.</returns>
        public static bool IsCredits(string? title)
            => !string.IsNullOrWhiteSpace(title) && CreditsPattern().IsMatch(title);

        /// <summary>
        /// Lines a book's files up with an edition's chapters.
        /// </summary>
        /// <param name="fileTicks">Each file's length, in ticks, in order.</param>
        /// <param name="chapters">The edition's chapters as Audible lists them.</param>
        /// <returns>The one place the files fit, or null when they fit nowhere or in more than one place.</returns>
        public static AudnexusChapterShapeMatch? Match(IReadOnlyList<long> fileTicks, IReadOnlyList<AudnexusChapter>? chapters)
        {
            ArgumentNullException.ThrowIfNull(fileTicks);

            var count = fileTicks.Count;
            if (count < FewestFiles || chapters is null || fileTicks.Any(ticks => ticks <= 0))
            {
                return null;
            }

            var book = chapters
                .Where(chapter => chapter is not null && chapter.LengthMs > 0 && !IsCredits(chapter.Title))
                .OrderBy(chapter => chapter.StartOffsetMs)
                .ToList();
            if (book.Count < count)
            {
                return null;
            }

            var fileTotal = (double)fileTicks.Sum();
            var fits = new List<AudnexusChapterShapeMatch>();
            for (var offset = 0; offset <= book.Count - count; offset++)
            {
                // The run of chapters has to account for the files' time: with
                // three files the one middle file is all the evidence there is,
                // and The Purloined Poodle's three equal hour-long parts took
                // chapters 2 to 4, 75 of the book's 177 minutes (2026-10-09).
                var run = book.Skip(offset).Take(count).Sum(chapter => chapter.LengthMs * (double)TimeSpan.TicksPerMillisecond);
                if (Math.Abs((run / fileTotal) - 1) > RuntimeTolerance)
                {
                    continue;
                }

                var ratios = new double[count];
                for (var i = 0; i < count; i++)
                {
                    ratios[i] = book[offset + i].LengthMs * (double)TimeSpan.TicksPerMillisecond / fileTicks[i];
                }

                var median = Median(ratios.Skip(1).Take(count - 2));
                if (Math.Abs(median - 1) > RuntimeTolerance)
                {
                    continue;
                }

                var off = Enumerable.Range(0, count).Where(i => Math.Abs((ratios[i] / median) - 1) > LengthTolerance).ToList();
                if (off.Any(i => i > 0 && i < count - 1))
                {
                    continue;
                }

                fits.Add(new AudnexusChapterShapeMatch
                {
                    Offset = offset,
                    MedianRatio = median,
                    Off = off,
                    Titles = book.Skip(offset).Take(count).Select(chapter => chapter.Title?.Trim() ?? string.Empty).ToList(),
                });
            }

            // Two places that both fit is no answer: one of them names every
            // chapter after its neighbour.
            return fits.Count == 1 ? fits[0] : null;
        }

        /// <summary>
        /// The book's chapters with the matched titles: each file's own start, the edition's name.
        /// </summary>
        /// <param name="existing">The chapters the book has now, one per file.</param>
        /// <param name="titles">The titles, one per file.</param>
        /// <returns>The renamed chapters; a blank title keeps the file's name.</returns>
        public static IReadOnlyList<ChapterInfo> Rename(IReadOnlyList<ChapterInfo> existing, IReadOnlyList<string> titles)
        {
            ArgumentNullException.ThrowIfNull(existing);
            ArgumentNullException.ThrowIfNull(titles);

            if (existing.Count != titles.Count)
            {
                throw new ArgumentException("One title per chapter.", nameof(titles));
            }

            return existing.Select((chapter, i) => new ChapterInfo
            {
                Name = string.IsNullOrWhiteSpace(titles[i]) ? chapter.Name : titles[i].Trim(),
                StartPositionTicks = chapter.StartPositionTicks,
                ImagePath = chapter.ImagePath,
                ImageDateModified = chapter.ImageDateModified,
            }).ToList();
        }

        private static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(value => value).ToList();
            if (sorted.Count == 0)
            {
                return double.NaN;
            }

            var middle = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        }

        [GeneratedRegex(@"^\s*(?:(?:opening|closing|beginning|end|ending)\s+)?credits\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex CreditsPattern();
    }
}

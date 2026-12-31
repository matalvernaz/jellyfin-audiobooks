using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Finds an Audible edition whose chapters a book's files are, and names the file chapters after them.
    /// </summary>
    /// <remarks>
    /// For a split book whose chapters are its files, named after them, where the
    /// exact overlay could not be used. The editions compared are the known ASIN's,
    /// or else what Audible's catalogue finds for the book's title and author the
    /// way <see cref="AudnexusBookProvider"/> searches it: every edition whose title
    /// and author agree and whose running time is within
    /// <see cref="AudnexusChapterShape.RuntimeTolerance"/>, closest first, not only an
    /// unambiguous one, because the edition sought is by definition not the one in
    /// hand. The titles searched are the book's name, its album and its folder's
    /// name, each without what a file adds to a title ("(Unabridged)", "01-41",
    /// "Book 8"), until one finds an edition. What came of it is remembered per
    /// book (<see cref="AudibleChapterShapeConfiguration"/>): a full refresh lays
    /// the file names down again and the match is put back without a request, and
    /// a book nothing fitted is not searched for again for <see cref="RecheckAfter"/>.
    /// </remarks>
    public sealed partial class AudnexusChapterNamer
    {
        /// <summary>
        /// How long a book nothing fitted is left before Audible is asked again.
        /// </summary>
        public static readonly TimeSpan RecheckAfter = TimeSpan.FromDays(30);

        /// <summary>
        /// How many editions' chapter lists are fetched for one book at most.
        /// </summary>
        private const int MostEditions = 5;

        /// <summary>
        /// How many results one catalogue search asks for.
        /// </summary>
        private const int SearchLimit = 10;

        private static readonly object _storeLock = new();

        private readonly AudnexusApi _api;
        private readonly IConfigurationManager _configuration;
        private readonly ILogger _logger;
        private readonly TimeProvider _time;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudnexusChapterNamer"/> class.
        /// </summary>
        /// <param name="api">The audnex.us and catalogue client.</param>
        /// <param name="configuration">The configuration manager the records are kept by.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="time">The clock; null for the system's.</param>
        public AudnexusChapterNamer(AudnexusApi api, IConfigurationManager configuration, ILogger logger, TimeProvider? time = null)
        {
            _api = api;
            _configuration = configuration;
            _logger = logger;
            _time = time ?? TimeProvider.System;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        /// <summary>
        /// Names a book's file chapters after an edition's chapters, if one fits.
        /// </summary>
        /// <param name="book">The book.</param>
        /// <param name="existing">The chapters it has now.</param>
        /// <param name="knownAsin">The book's ASIN, when one is known; then that edition alone is compared.</param>
        /// <param name="knownChapters">That edition's chapters, when already fetched; null to fetch them.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The renamed chapters, or null to leave the book's alone.</returns>
        public async Task<IReadOnlyList<ChapterInfo>?> NameAsync(
            AudioBook book,
            IReadOnlyList<ChapterInfo> existing,
            string? knownAsin,
            AudnexusChapters? knownChapters,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(existing);

            // Only a book whose chapters are exactly its files: one whose files
            // carry chapters of their own came by them honestly.
            var lengths = AudnexusChapterShape.FileLengths(existing, book.Path, book.AdditionalParts, book.RunTimeTicks);
            if (lengths is null)
            {
                return null;
            }

            var fingerprint = Fingerprint(lengths);
            var known = Recall(book.Id);
            if (known is not null && string.Equals(known.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                if (known.Named && known.Titles?.Length == existing.Count)
                {
                    _logger.LogDebug("Chapter names of {Book} put back from {Asin}, as compared on {Checked}", book.Name, known.Asin, known.CheckedAt);
                    return AudnexusChapterShape.Rename(existing, known.Titles);
                }

                if (!known.Named && Now - known.CheckedAt < RecheckAfter)
                {
                    _logger.LogDebug("No Audible edition fitted {Book} on {Checked}; not asked again before {Again}", book.Name, known.CheckedAt, known.CheckedAt + RecheckAfter);
                    return null;
                }
            }

            _logger.LogDebug("Comparing the files of {Book} with Audible's chapter lists{Known}", book.Name, string.IsNullOrWhiteSpace(knownAsin) ? string.Empty : " for " + knownAsin);

            var (match, asin, reason) = await CompareAsync(book, lengths, knownAsin, knownChapters, cancellationToken).ConfigureAwait(false);
            Remember(new AudibleChapterShapeRecord
            {
                ItemId = book.Id,
                Fingerprint = fingerprint,
                Named = match is not null,
                Asin = asin,
                Offset = match?.Offset ?? 0,
                Titles = match?.Titles.ToArray() ?? Array.Empty<string>(),
                CheckedAt = Now,
                Reason = reason,
            });

            if (match is null)
            {
                _logger.LogDebug("No Audible edition's chapters fit the files of {Book}: {Reason}", book.Name, reason);
                return null;
            }

            _logger.LogInformation(
                "Named the {Count} file chapters of {Book} after the chapters of Audible's {Asin} (from its chapter {First}; ratio {Ratio:F3}; off at the ends: {Off})",
                existing.Count,
                book.Name,
                asin,
                match.Offset + 1,
                match.MedianRatio,
                match.Off.Count);
            return AudnexusChapterShape.Rename(existing, match.Titles);
        }

        /// <summary>
        /// The words a title is searched by: before its subtitle, without a leading number or a trailing bracket; then, if it differs, without a trailing part, book or range number as well.
        /// </summary>
        /// <param name="title">The title as the tags or the folder have it.</param>
        /// <returns>The search terms, most faithful first; none when nothing is left.</returns>
        /// <remarks>
        /// The number is tried second, not stripped outright, because some titles
        /// end in one ("Fahrenheit 451") and others carry a file's ("Unbound 01-41").
        /// </remarks>
        internal static IEnumerable<string> SearchTerms(string? title)
        {
            var bare = Strip(AudnexusMatch.SearchTitle(title), TrailingBracketPattern());
            if (bare.Length > 0 && !LeadingBracketPattern().IsMatch(bare))
            {
                yield return bare;
            }

            var unnumbered = Strip(bare, TrailingNumberPattern());
            if (unnumbered.Length > 0 && !string.Equals(unnumbered, bare, StringComparison.Ordinal) && !LeadingBracketPattern().IsMatch(unnumbered))
            {
                yield return unnumbered;
            }
        }

        /// <summary>
        /// Whether a name credited as a book's author is GraphicAudio, the producer: Audible credits the writer, so no edition could agree.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns><c>true</c> for "GraphicAudio", "Graphic Audio LLC." and the like.</returns>
        /// <remarks>
        /// 1,960 of the 2,358 books in /graphic name it as their artist
        /// (2026-10-09); searching for them would cost thousands of requests that
        /// can only come back empty.
        /// </remarks>
        internal static bool IsProducer(string? name)
            => AudnexusMatch.Normalise(name).Replace(" ", string.Empty, StringComparison.Ordinal).StartsWith("graphicaudio", StringComparison.Ordinal);

        private static string Strip(string text, Regex trailing)
        {
            string before;
            do
            {
                before = text;
                text = trailing.Replace(text, string.Empty).Trim().TrimEnd('-', '\u2013', '\u2014', ',', ':', ';', '.').Trim();
            }
            while (!string.Equals(before, text, StringComparison.Ordinal));

            return text;
        }

        private static string Fingerprint(IReadOnlyList<long> lengths)
            => string.Create(CultureInfo.InvariantCulture, $"{lengths.Count} files, {Math.Round(lengths.Sum() / (double)TimeSpan.TicksPerSecond)} s");

        private static bool WithinRuntime(double localMinutes, double remoteMinutes)
            => localMinutes > 0 && remoteMinutes > 0 && Math.Abs(remoteMinutes - localMinutes) / localMinutes <= AudnexusChapterShape.RuntimeTolerance;

        private async Task<(AudnexusChapterShapeMatch? Match, string? Asin, string Reason)> CompareAsync(
            AudioBook book,
            IReadOnlyList<long> lengths,
            string? knownAsin,
            AudnexusChapters? knownChapters,
            CancellationToken cancellationToken)
        {
            var localMinutes = lengths.Sum() / (double)TimeSpan.TicksPerMinute;
            IReadOnlyList<string> editions;
            if (!string.IsNullOrWhiteSpace(knownAsin))
            {
                editions = new[] { knownAsin.Trim() };
            }
            else
            {
                editions = await SearchAsync(book, localMinutes, cancellationToken).ConfigureAwait(false);
                if (editions.Count == 0)
                {
                    return (null, null, "no edition on Audible with this title and author and a running time within 25%");
                }
            }

            foreach (var asin in editions.Take(MostEditions))
            {
                var chapters = knownChapters is not null && string.Equals(asin, knownAsin?.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? knownChapters
                    : await _api.GetChaptersAsync(asin, cancellationToken).ConfigureAwait(false);
                if (chapters?.Chapters is not { Count: > 0 } list)
                {
                    continue;
                }

                var extentMinutes = list.Max(chapter => chapter.StartOffsetMs + chapter.LengthMs) / 60000.0;
                if (!WithinRuntime(localMinutes, extentMinutes))
                {
                    continue;
                }

                var match = AudnexusChapterShape.Match(lengths, list);
                if (match is not null)
                {
                    return (match, asin, string.Empty);
                }
            }

            return (null, null, "the chapters of " + string.Join(", ", editions.Take(MostEditions)) + " do not fit the files");
        }

        private async Task<IReadOnlyList<string>> SearchAsync(AudioBook book, double localMinutes, CancellationToken cancellationToken)
        {
            var authors = (book.AlbumArtists ?? Array.Empty<string>())
                .Concat(book.Artists ?? Array.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name) && !IsProducer(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (authors.Count == 0)
            {
                // An author has to agree, so a search without one can find nothing to use.
                return Array.Empty<string>();
            }

            var author = authors[0];
            var searchAuthor = AudnexusMatch.SearchAuthor(author);
            var folder = string.IsNullOrEmpty(book.Path) ? null : Path.GetFileName(Path.GetDirectoryName(book.Path));
            var titles = new[] { book.Name, book.Album, folder }
                .SelectMany(SearchTerms)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var title in titles)
            {
                var found = await _api.SearchAsync(title, author, SearchLimit, cancellationToken).ConfigureAwait(false);
                if (found.Count == 0 && !string.Equals(searchAuthor, author, StringComparison.Ordinal))
                {
                    found = await _api.SearchAsync(title, searchAuthor, SearchLimit, cancellationToken).ConfigureAwait(false);
                }

                var agreeing = found
                    .Where(product => AudnexusMatch.TitlesAgree(title, product.Title)
                        && AudnexusMatch.AuthorsAgree(authors, product.Authors)
                        && (product.RuntimeLengthMin is not > 0 || WithinRuntime(localMinutes, product.RuntimeLengthMin.Value)))
                    .GroupBy(product => product.Asin, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.First())
                    .OrderBy(product => product.RuntimeLengthMin is > 0 ? Math.Abs(product.RuntimeLengthMin.Value - localMinutes) : double.MaxValue)
                    .Select(product => product.Asin)
                    .ToList();
                if (agreeing.Count > 0)
                {
                    return agreeing;
                }
            }

            return Array.Empty<string>();
        }

        private AudibleChapterShapeRecord? Recall(Guid itemId)
        {
            lock (_storeLock)
            {
                return Store().Books?.FirstOrDefault(record => record is not null && record.ItemId.Equals(itemId));
            }
        }

        private void Remember(AudibleChapterShapeRecord record)
        {
            lock (_storeLock)
            {
                var store = Store();
                store.Books = (store.Books ?? Array.Empty<AudibleChapterShapeRecord>())
                    .Where(known => known is not null && !known.ItemId.Equals(record.ItemId))
                    .Append(record)
                    .ToArray();
                _configuration.SaveConfiguration(AudibleChapterShapeConfigurationStore.Key, store);
            }
        }

        private AudibleChapterShapeConfiguration Store()
            => _configuration.GetConfiguration<AudibleChapterShapeConfiguration>(AudibleChapterShapeConfigurationStore.Key);

        [GeneratedRegex(@"\s*[\(\[][^\(\)\[\]]*[\)\]]\s*$", RegexOptions.CultureInvariant)]
        private static partial Regex TrailingBracketPattern();

        [GeneratedRegex(@"[\s\-–—,]*(?:\b(?:part|pt\.?|book|disc|disk|cd|volume|vol\.?)\s*)?\d+(?:\s*(?:-|of)\s*\d+)?\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
        private static partial Regex TrailingNumberPattern();

        [GeneratedRegex(@"^\s*[\(\[]", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingBracketPattern();
    }
}

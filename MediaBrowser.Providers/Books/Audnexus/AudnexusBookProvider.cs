#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Fills in an audiobook from Audible's catalogue, by way of audnex.us.
    /// </summary>
    /// <remarks>
    /// Jellyfin ships no remote provider for <see cref="AudioBook"/> at all —
    /// the service that would drive one already exists and has nothing to drive.
    /// This is that missing piece, and it is a new file in a new directory
    /// discovered by assembly scan, so it costs nothing to rebase.
    ///
    /// What it is really for is filling gaps. Embedded narrator, publisher,
    /// description and series tags remain authoritative when present; Audnexus
    /// supplies the same fields for the large number of books whose files do not
    /// carry them. Series name and position are what turn fifteen files into a
    /// sequence a listener can navigate without inspecting a shelf.
    /// </remarks>
    public class AudnexusBookProvider : IRemoteMetadataProvider<AudioBook, SongInfo>, IHasOrder
    {
        /// <summary>
        /// The provider id an ASIN is stored under.
        /// </summary>
        public const string ProviderKey = "Audible";

        private const int SearchLimit = 5;

        private readonly AudnexusApi _api;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger<AudnexusBookProvider> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudnexusBookProvider"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="libraryManager">The library manager.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        /// <remarks>
        /// Builds its own <see cref="AudnexusApi"/> rather than taking one from
        /// the container. Providers are constructed by assembly scan, so every
        /// constructor argument has to be resolvable, and registering one more
        /// service would mean editing a startup file that changes upstream —
        /// for a helper nothing else uses.
        /// </remarks>
        public AudnexusBookProvider(
            IHttpClientFactory httpClientFactory,
            ILibraryManager libraryManager,
            ILoggerFactory loggerFactory)
        {
            _httpClientFactory = httpClientFactory;
            _libraryManager = libraryManager;
            _logger = loggerFactory.CreateLogger<AudnexusBookProvider>();
            _api = new AudnexusApi(httpClientFactory, loggerFactory.CreateLogger<AudnexusApi>());
        }

        /// <inheritdoc />
        public string Name => "Audnexus";

        /// <inheritdoc />
        public int Order => 1;

        /// <inheritdoc />
        public async Task<MetadataResult<AudioBook>> GetMetadata(SongInfo info, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(info);

            var result = new MetadataResult<AudioBook> { HasMetadata = false };

            // A part of a split book refreshes like any item, but it is not a
            // book to go shopping for. Its title tag usually carries the book's
            // own name, so a search here would confidently retitle thousands of
            // parts and hang the book's series data on every one of them.
            if (IsOwnedPart(info.Path))
            {
                return result;
            }

            var asin = AudnexusMatch.FindAsin(info.ProviderIds, info.Path);
            var queriedById = !string.IsNullOrEmpty(asin);
            AudibleProduct product = null;

            if (!queriedById)
            {
                product = await FindByNameAsync(info, cancellationToken).ConfigureAwait(false);
                asin = product?.Asin;
            }

            if (string.IsNullOrEmpty(asin))
            {
                return result;
            }

            var book = await _api.GetBookAsync(asin, cancellationToken).ConfigureAwait(false);
            if (book is null)
            {
                // A 404 from audnex.us is an answer about that index, not about the
                // book. It carries nothing for most ASINs minted in the last couple
                // of years, and bailing here threw away a series Audible's own
                // record was already holding — for a book whose files name no
                // series, that is the difference between a shelf and a stray.
                product ??= await _api.GetProductAsync(asin, cancellationToken).ConfigureAwait(false);
                if (product is null)
                {
                    return result;
                }

                result.Item = BuildFromProduct(product);
                result.QueriedById = queriedById;
                result.HasMetadata = true;
                ApplySeries(result.Item, product);

                foreach (var credit in product.Authors ?? [])
                {
                    Add(result, credit?.Name, PersonKind.Author);
                }

                // The half this fallback used to leave out. Every recently
                // released book took this path and came back with a title, an
                // author and a series, and silence where the narrator belongs
                // -- which is the field the author/narrator screen exists for,
                // and the one thing that tells two deliberately kept editions
                // of the same book apart.
                foreach (var reader in product.Narrators ?? [])
                {
                    Add(result, reader?.Name, PersonKind.Narrator);
                }

                _logger.LogDebug(
                    "Audnexus fell back to Audible's catalogue for {Title} at {Asin}{Series}",
                    info.Name,
                    asin,
                    string.IsNullOrWhiteSpace(result.Item.SeriesName)
                        ? string.Empty
                        : $" ({result.Item.SeriesName} #{result.Item.IndexNumber})");

                return result;
            }

            result.Item = Build(book);
            result.QueriedById = queriedById;
            result.HasMetadata = true;

            // audnex.us routinely carries no series for the first book of one,
            // and no position for plenty more, while Audible's own record for
            // the same ASIN has both. That gap is the difference between a
            // series showing one book and showing all of them. The catalogue
            // record is already in hand when the ASIN came from a search, so
            // this costs a request only when the ASIN came off the path.
            if (string.IsNullOrWhiteSpace(result.Item.SeriesName) || result.Item.IndexNumber is null)
            {
                product ??= await _api.GetProductAsync(asin, cancellationToken).ConfigureAwait(false);
                ApplySeries(result.Item, product);
            }

            foreach (var author in book.Authors ?? [])
            {
                Add(result, author?.Name, PersonKind.Author);
            }

            foreach (var narrator in book.Narrators ?? [])
            {
                Add(result, narrator?.Name, PersonKind.Narrator);
            }

            // Reads the settled item rather than the audnex.us response, so the
            // line tells the truth about a series that came from the fallback.
            _logger.LogDebug(
                "Audnexus matched {Title} to {Asin}{Series}",
                info.Name,
                asin,
                string.IsNullOrWhiteSpace(result.Item.SeriesName)
                    ? string.Empty
                    : $" ({result.Item.SeriesName} #{result.Item.IndexNumber})");

            return result;
        }

        /// <inheritdoc />
        public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SongInfo searchInfo, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(searchInfo);

            var candidates = await _api.SearchAsync(
                searchInfo.Name,
                FirstAuthor(searchInfo),
                SearchLimit,
                cancellationToken).ConfigureAwait(false);

            return candidates.Select(c => new RemoteSearchResult
            {
                Name = c.Title,
                SearchProviderName = Name,
                Overview = c.Subtitle,
                ProviderIds = new Dictionary<string, string> { [ProviderKey] = c.Asin }
            });
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => _httpClientFactory.CreateClient(NamedClient.Default).GetAsync(url, cancellationToken);

        /// <summary>
        /// Searches Audible by title and author, and accepts the answer only if it is unambiguous.
        /// </summary>
        /// <remarks>
        /// Returns the catalogue record rather than its ASIN because the caller
        /// needs the series off it when audnex.us has none.
        /// </remarks>
        private async Task<AudibleProduct> FindByNameAsync(SongInfo info, CancellationToken cancellationToken)
        {
            var author = FirstAuthor(info);
            var candidates = await _api.SearchAsync(
                info.Name, author, SearchLimit, cancellationToken).ConfigureAwait(false);

            // Retried rather than replaced. A title whose colon is genuinely
            // part of it keeps the query that already answers, and the second
            // query only ever runs where the first found nothing at all.
            // The author is cleaned on the same side of the search as the title,
            // for the same reason. The retry has to fire on an author-only change
            // as well: a clean title beside a polluted artist tag is the common
            // shape, and a guard that watches only the title never reaches it.
            var searchTitle = AudnexusMatch.SearchTitle(info.Name);
            var searchAuthor = AudnexusMatch.SearchAuthor(author);
            var retryTitle = searchTitle.Length > 0 ? searchTitle : info.Name;
            if (candidates.Count == 0
                && (!string.Equals(retryTitle, info.Name, StringComparison.Ordinal)
                    || !string.Equals(searchAuthor, author, StringComparison.Ordinal)))
            {
                candidates = await _api.SearchAsync(
                    retryTitle, searchAuthor, SearchLimit, cancellationToken).ConfigureAwait(false);
            }

            var authors = (info.AlbumArtists ?? []).Concat(info.Artists ?? []);
            var chosen = AudnexusMatch.Choose(info.Name, authors, candidates);

            if (chosen is null)
            {
                _logger.LogDebug(
                    "Audnexus found {Count} candidates for {Title} by {Author} and trusted none of them",
                    candidates.Count,
                    info.Name,
                    author);
            }

            return candidates.FirstOrDefault(c => string.Equals(c.Asin, chosen, StringComparison.OrdinalIgnoreCase));
        }

        private static string FirstAuthor(SongInfo info)
            => (info.AlbumArtists ?? []).Concat(info.Artists ?? [])
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

        /// <summary>
        /// Whether this path is a part some book owns, rather than a book of its own.
        /// </summary>
        /// <remarks>
        /// Lookup info carries no owner, so the item is found again by the same
        /// path-derived id the library gave it. Part one of a split book is the
        /// book itself and correctly answers false.
        /// </remarks>
        private bool IsOwnedPart(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            var id = _libraryManager.GetNewItemId(path, typeof(AudioBook));
            return _libraryManager.GetItemById(id) is AudioBook part && !part.OwnerId.IsEmpty();
        }

        internal static AudioBook Build(AudnexusBook book)
        {
            var item = new AudioBook
            {
                Name = book.Title,
                Tagline = book.Subtitle,
                // The long form. Audible's short "description" is a marketing
                // blurb; "summary" is the one worth reading aloud.
                Overview = string.IsNullOrWhiteSpace(book.Summary) ? book.Description : book.Summary,
                ProductionYear = AudnexusMatch.ReleaseDate(book.ReleaseDate)?.Year,
                PremiereDate = AudnexusMatch.ReleaseDate(book.ReleaseDate),
                OriginalLanguage = book.Language
            };

            item.SetProviderId(ProviderKey, book.Asin);

            if (book.SeriesPrimary is not null && !string.IsNullOrWhiteSpace(book.SeriesPrimary.Name))
            {
                item.SeriesName = book.SeriesPrimary.Name;
                item.SeriesPresentationUniqueKey = book.SeriesPrimary.Name;

                // Left unset for "0.5" and "1-4", which have no honest integer.
                var position = AudnexusMatch.ParseSeriesPosition(book.SeriesPrimary.Position);
                if (position.HasValue)
                {
                    item.IndexNumber = position;
                }
            }

            if (!string.IsNullOrWhiteSpace(book.PublisherName))
            {
                item.AddStudio(book.PublisherName);
            }

            if (!string.IsNullOrWhiteSpace(book.FormatType))
            {
                item.AddTag(book.FormatType.Trim());
            }

            // Audible returns tags alongside genres in the same list; only the
            // ones it calls a genre are worth carrying.
            foreach (var genre in book.Genres ?? [])
            {
                if (string.Equals(genre?.Type, "genre", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(genre.Name))
                {
                    item.AddGenre(genre.Name);
                }
            }

            return item;
        }

        /// <summary>
        /// Fills series name and position from Audible's own record, for what audnex.us left empty.
        /// </summary>
        /// <param name="item">The book being built.</param>
        /// <param name="product">Audible's catalogue record, or null.</param>
        /// <remarks>
        /// Only ever fills a gap. Audible lists a book under every series it
        /// belongs to at once — an anthology sits in its own and in the
        /// collection that reprinted it — so which entry to read depends on
        /// what is already known. With nothing known, the one Audible leads
        /// with, the same entry audnex.us would call primary. With a series
        /// already named, the entry naming that series and no other: a sequence
        /// quoted against a different series is a different number, not a
        /// better one.
        /// </remarks>
        internal static void ApplySeries(AudioBook item, AudibleProduct product)
        {
            var candidates = (product?.Series ?? [])
                .Where(s => !string.IsNullOrWhiteSpace(s?.Title))
                .ToArray();

            if (candidates.Length == 0)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(item.SeriesName))
            {
                var lead = candidates[0];
                item.SeriesName = lead.Title;
                item.SeriesPresentationUniqueKey = lead.Title;
                item.IndexNumber ??= AudnexusMatch.ParseSeriesPosition(lead.Sequence);
                return;
            }

            var known = AudnexusMatch.Normalise(item.SeriesName);
            var named = candidates.FirstOrDefault(
                s => string.Equals(AudnexusMatch.Normalise(s.Title), known, StringComparison.Ordinal));

            if (named is not null)
            {
                item.IndexNumber ??= AudnexusMatch.ParseSeriesPosition(named.Sequence);
            }
        }

        /// <summary>
        /// Builds an item from Audible's catalogue row, for a book audnex.us does not carry.
        /// </summary>
        /// <param name="product">The catalogue record.</param>
        /// <returns>An item holding the ASIN, ready for <see cref="ApplySeries"/>.</returns>
        /// <remarks>
        /// The name is deliberately left unset, and the merge's own safeguard
        /// against an empty incoming name is what makes that safe. audnex.us
        /// returns a title worth writing back; the catalogue row's carries the
        /// subtitle inline — "Demonhome: Champions of the Dawning Dragons, Book
        /// 3" — which is the pollution <see cref="AudnexusMatch.SearchTitle"/>
        /// exists to strip, so stamping it on would undo the file's cleaner one.
        ///
        /// The release date is carried, where this used to carry none. Most books
        /// released in the last couple of years reach this fallback, and a file
        /// tagged with a placeholder year kept it: six books showed the year 2000
        /// on 2026-09-24, one of them released that May. On a scan the date
        /// replaces the file's year; on a full refresh
        /// <see cref="AudioBookMetadataService"/> decides.
        /// </remarks>
        internal static AudioBook BuildFromProduct(AudibleProduct product)
        {
            var released = AudnexusMatch.ReleaseDate(product.ReleaseDate);
            var item = new AudioBook
            {
                PremiereDate = released,
                ProductionYear = released?.Year
            };
            item.SetProviderId(ProviderKey, product.Asin);

            if (!string.IsNullOrWhiteSpace(product.PublisherName))
            {
                item.AddStudio(product.PublisherName.Trim());
            }

            return item;
        }

        private static void Add(MetadataResult<AudioBook> result, string name, PersonKind kind)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                result.AddPerson(new PersonInfo { Name = name.Trim(), Type = kind });
            }
        }
    }
}

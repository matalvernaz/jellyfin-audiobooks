#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Talks to audnex.us, and to Audible's catalogue when an ASIN has to be found first.
    /// </summary>
    /// <remarks>
    /// Two services, because audnex.us has no search: it answers by ASIN only.
    /// Audible's own catalogue endpoint turns a title and author into one, which
    /// is the same two-step Audiobookshelf uses.
    ///
    /// Region matters. An ASIN present in one Audible marketplace is often
    /// absent from another — a Canadian library hits `REGION_UNAVAILABLE` on the
    /// default `us` constantly — so the configured region is tried first and the
    /// others after it.
    /// </remarks>
    public class AudnexusApi
    {
        private const string AudnexusBase = "https://api.audnex.us";
        private const string AudibleCatalogue = "https://api.audible.com/1.0/catalog/products";

        /// <summary>
        /// How long any one catalogue or audnex call may take.
        /// </summary>
        /// <remarks>
        /// Metadata is an enrichment and a scan must not wait on it. The
        /// framework's own default is 100 seconds, which over four regions and
        /// three calls is twenty minutes for one book nobody is waiting for.
        /// </remarks>
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Marketplaces to try, in order.
        /// </summary>
        private static readonly string[] _regions = ["ca", "us", "uk", "au"];

        /// <summary>
        /// Audible's own hosts for the same marketplaces, in the same order.
        /// </summary>
        /// <remarks>
        /// Audible splits marketplaces by hostname where audnex.us takes a
        /// query parameter, so the two cannot share one list of names.
        /// </remarks>
        private static readonly string[] _catalogueHosts =
        [
            "https://api.audible.ca",
            "https://api.audible.com",
            "https://api.audible.co.uk",
            "https://api.audible.com.au"
        ];

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<AudnexusApi> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudnexusApi"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="logger">The logger.</param>
        public AudnexusApi(IHttpClientFactory httpClientFactory, ILogger<AudnexusApi> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        /// <summary>
        /// Fetches a book by ASIN, trying each marketplace until one has it.
        /// </summary>
        /// <param name="asin">The Audible ASIN.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The book, or null if no marketplace carries it.</returns>
        public async Task<AudnexusBook> GetBookAsync(string asin, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(asin))
            {
                return null;
            }

            var client = _httpClientFactory.CreateClient(NamedClient.Default);

            foreach (var region in _regions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var url = $"{AudnexusBase}/books/{Uri.EscapeDataString(asin)}?region={region}";
                var book = await TryGetAsync<AudnexusBook>(client, url, cancellationToken).ConfigureAwait(false);

                // A region that does not stock the book answers with an error
                // object rather than a 404, so the ASIN field is what says the
                // response is really a book.
                if (!string.IsNullOrEmpty(book?.Asin))
                {
                    return book;
                }
            }

            return null;
        }

        /// <summary>
        /// Fetches the chapter list for a book.
        /// </summary>
        /// <param name="asin">The Audible ASIN.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The chapters, or null when none are published.</returns>
        public async Task<AudnexusChapters> GetChaptersAsync(string asin, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(asin))
            {
                return null;
            }

            var client = _httpClientFactory.CreateClient(NamedClient.Default);

            foreach (var region in _regions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var url = $"{AudnexusBase}/books/{Uri.EscapeDataString(asin)}/chapters?region={region}";
                var chapters = await TryGetAsync<AudnexusChapters>(client, url, cancellationToken).ConfigureAwait(false);

                if (chapters?.Chapters is { Count: > 0 })
                {
                    return chapters;
                }
            }

            return null;
        }

        /// <summary>
        /// Fetches Audible's own catalogue record for an ASIN.
        /// </summary>
        /// <param name="asin">The Audible ASIN.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The record, or null if no marketplace describes it.</returns>
        /// <remarks>
        /// Worth a second request only because audnex.us and Audible disagree
        /// about series: audnex routinely carries none for the first book of
        /// one, where Audible's record has it. Tries each marketplace because a
        /// book absent from one is answered with a stub rather than a 404, and
        /// a stub is indistinguishable from a book nobody filed a series for.
        /// </remarks>
        public async Task<AudibleProduct> GetProductAsync(string asin, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(asin))
            {
                return null;
            }

            var client = _httpClientFactory.CreateClient(NamedClient.Default);

            foreach (var host in _catalogueHosts)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var url = $"{host}/1.0/catalog/products/{Uri.EscapeDataString(asin)}"
                    // `contributors` carries narrators as well as authors, and
                    // `media` carries the cover. Both were being paid for and
                    // neither was being read -- see AudibleProduct.
                    + "?response_groups=contributors,product_desc,product_extended_attrs,media,series";

                var response = await TryGetAsync<AudibleProductResponse>(client, url, cancellationToken)
                    .ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(response?.Product?.Title))
                {
                    return response.Product;
                }
            }

            return null;
        }

        /// <summary>
        /// Finds candidate ASINs for a title and author.
        /// </summary>
        /// <param name="title">The book's title.</param>
        /// <param name="author">The author, or null.</param>
        /// <param name="limit">How many candidates to return.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Candidates, best first, possibly empty.</returns>
        /// <remarks>
        /// Audible's catalogue, not audnex.us, which cannot search. Deliberately
        /// returns candidates rather than picking one: the caller has the title
        /// and author to check a match against, and this has neither the runtime
        /// nor the judgement to decide.
        /// </remarks>
        public async Task<IReadOnlyList<AudibleProduct>> SearchAsync(
            string title,
            string author,
            int limit,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return Array.Empty<AudibleProduct>();
            }

            var query = $"?title={Uri.EscapeDataString(title)}"
                + (string.IsNullOrWhiteSpace(author) ? string.Empty : $"&author={Uri.EscapeDataString(author)}")
                + $"&num_results={limit.ToString(CultureInfo.InvariantCulture)}"
                + "&products_sort_by=Relevance&response_groups=contributors,product_desc,product_attrs,series";

            // contributors is what carries the authors. Without it Audible
            // returns an empty author list on every hit, and a matcher that
            // requires an author to agree then refuses everything, silently.
            // product_attrs carries the release date, which the catalogue
            // fallback puts on a book audnex.us does not have.

            var client = _httpClientFactory.CreateClient(NamedClient.Default);
            var result = await TryGetAsync<AudibleSearchResponse>(
                client, AudibleCatalogue + query, cancellationToken).ConfigureAwait(false);

            return result?.Products?.Where(p => !string.IsNullOrEmpty(p.Asin)).ToArray()
                ?? Array.Empty<AudibleProduct>();
        }

        /// <summary>
        /// A GET that answers null rather than throwing.
        /// </summary>
        /// <remarks>
        /// Metadata is an enrichment. A remote service that is slow, rate-limited
        /// or simply down must not fail the scan that was importing a library.
        /// </remarks>
        private async Task<T> TryGetAsync<T>(HttpClient client, string url, CancellationToken cancellationToken)
            where T : class
        {
            // NamedClient.Default carries no timeout, so the framework default
            // of 100 seconds applied -- four regions times three calls is up to
            // twenty minutes of a scan spent on one hung book, and the only
            // trace was a single Debug line nobody has Debug on for.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(RequestTimeout);

            try
            {
                using var response = await client.GetAsync(url, deadline.Token).ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                {
                    // The catalogue's honest "no such book here". Not worth a
                    // warning: it is the ordinary answer for a book a
                    // marketplace does not stock.
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    // Warning, and with the status, because this is the case
                    // that reads to everyone downstream as "not in the
                    // catalogue" and is nothing of the kind. Books recorded as
                    // having no ASIN "for no code reason" are this.
                    _logger.LogWarning(
                        "Audnexus refused {Url} with {Status}",
                        url,
                        (int)response.StatusCode);
                    return null;
                }

                return await response.Content
                    .ReadFromJsonAsync<T>(cancellationToken: deadline.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Audnexus did not answer {Url} within {Timeout}", url, RequestTimeout);
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Audnexus request failed: {Url}", url);
                return null;
            }
        }
    }
}

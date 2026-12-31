#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Asks Apple's podcast catalogue, which needs no key, what a title is and where its feed lives.
    /// </summary>
    /// <remarks>
    /// The catalogue is only ever a way to find a feed. Once one is known the
    /// feed itself answers for the podcast, and the catalogue is not asked again
    /// except for artwork.
    /// </remarks>
    public class ItunesPodcastCatalogue
    {
        /// <summary>
        /// How many titles a search asks for. Enough that the wanted one is
        /// among them alongside its translations and re-uploads.
        /// </summary>
        public const int SearchLimit = 10;

        private const string SearchEndpoint = "https://itunes.apple.com/search";
        private const string LookupEndpoint = "https://itunes.apple.com/lookup";

        /// <summary>
        /// How long one catalogue call may take. A scan must not wait on it.
        /// </summary>
        private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(15);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ItunesPodcastCatalogue> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="ItunesPodcastCatalogue"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="logger">The logger.</param>
        public ItunesPodcastCatalogue(IHttpClientFactory httpClientFactory, ILogger<ItunesPodcastCatalogue> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        /// <summary>
        /// Podcasts whose titles match a term, with a feed each.
        /// </summary>
        /// <param name="term">Words from the title.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>What the catalogue offers, in its order; empty on any failure.</returns>
        public async Task<IReadOnlyList<ItunesPodcast>> SearchAsync(string term, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(term))
            {
                return Array.Empty<ItunesPodcast>();
            }

            var url = SearchEndpoint
                + "?media=podcast&entity=podcast&limit=" + SearchLimit.ToString(CultureInfo.InvariantCulture)
                + "&term=" + Uri.EscapeDataString(term.Trim());
            var response = await TryGetAsync(url, cancellationToken).ConfigureAwait(false);
            if (response?.Results is null)
            {
                return Array.Empty<ItunesPodcast>();
            }

            return response.Results
                .Where(result => result is not null && !string.IsNullOrWhiteSpace(result.FeedUrl))
                .ToList();
        }

        /// <summary>
        /// One podcast by Apple's identifier.
        /// </summary>
        /// <param name="collectionId">The identifier, as digits.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The podcast, or null when the catalogue has no such thing or did not answer.</returns>
        public async Task<ItunesPodcast> LookupAsync(string collectionId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(collectionId)
                || !long.TryParse(collectionId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                return null;
            }

            var url = LookupEndpoint + "?entity=podcast&id=" + id.ToString(CultureInfo.InvariantCulture);
            var response = await TryGetAsync(url, cancellationToken).ConfigureAwait(false);
            return response?.Results?.FirstOrDefault(result => result is not null && result.CollectionId == id);
        }

        private async Task<ItunesSearchResponse> TryGetAsync(string url, CancellationToken cancellationToken)
        {
            var client = _httpClientFactory.CreateClient(NamedClient.Podcasts);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_requestTimeout);

            try
            {
                using var response = await client.GetAsync(new Uri(url), deadline.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                {
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Apple's podcast catalogue refused {Url} with {Status}", url, (int)response.StatusCode);
                    return null;
                }

                return await response.Content
                    .ReadFromJsonAsync<ItunesSearchResponse>(cancellationToken: deadline.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning(ex, "Apple's podcast catalogue could not be asked at {Url}", url);
                return null;
            }
        }
    }
}

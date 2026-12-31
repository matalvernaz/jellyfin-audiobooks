#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Finds cover art for an audiobook, from Audible by way of audnex.us.
    /// </summary>
    /// <remarks>
    /// Jellyfin can already pull art out of a file that carries it
    /// (<c>AudioImageProvider</c>) and can already read a <c>cover.jpg</c> sitting
    /// beside it. What it has never had is anywhere to *look* when a book has
    /// neither: no remote image provider in the tree supports
    /// <see cref="AudioBook"/>, or even plain audio — the one audio provider that
    /// exists serves <c>MusicAlbum</c> only. Audiobookshelf's equivalent chain
    /// ends in an online lookup, and this is that missing last step.
    ///
    /// Which is the point: a book added next month gets its cover because the
    /// server went and found one, not because somebody re-ran an import.
    ///
    /// The ASIN comes from whatever <see cref="AudnexusBookProvider"/> already
    /// established, so the matching judgement is made once, in one place, and is
    /// not repeated here with a second chance to get it wrong.
    /// </remarks>
    public class AudnexusImageProvider : IRemoteImageProvider, IHasOrder
    {
        private readonly AudnexusApi _api;
        private readonly IHttpClientFactory _httpClientFactory;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudnexusImageProvider"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public AudnexusImageProvider(
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory)
        {
            _httpClientFactory = httpClientFactory;
            _api = new AudnexusApi(httpClientFactory, loggerFactory.CreateLogger<AudnexusApi>());
        }

        /// <inheritdoc />
        public string Name => "Audnexus";

        /// <inheritdoc />
        /// <remarks>
        /// After the providers that read the file itself. Art embedded in the
        /// book, or placed beside it deliberately, is the edition in hand and
        /// beats anything a catalogue offers.
        /// </remarks>
        public int Order => 3;

        /// <inheritdoc />
        public bool Supports(BaseItem item) => item is AudioBook;

        /// <inheritdoc />
        public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

        /// <inheritdoc />
        public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(item);

            // Only an ASIN already settled on. Searching again here would let a
            // book acquire the cover of a title it was never matched to.
            var asin = item.GetProviderId(AudnexusBookProvider.ProviderKey);
            if (string.IsNullOrWhiteSpace(asin))
            {
                return Array.Empty<RemoteImageInfo>();
            }

            var book = await _api.GetBookAsync(asin, cancellationToken).ConfigureAwait(false);
            var url = book?.Image;

            if (string.IsNullOrWhiteSpace(url))
            {
                // audnex.us does not carry every book, and for the ones it misses
                // it answers with no image rather than an error. The metadata
                // already falls back to Audible's own product record for exactly
                // this; the cover did not, so those books simply had none. Same
                // ASIN, already settled -- this searches for nothing.
                var product = await _api.GetProductAsync(asin, cancellationToken).ConfigureAwait(false);
                url = product?.LargestImage;
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                return Array.Empty<RemoteImageInfo>();
            }

            return new[]
            {
                new RemoteImageInfo
                {
                    ProviderName = Name,
                    Url = url,
                    Type = ImageType.Primary
                }
            };
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => _httpClientFactory.CreateClient(NamedClient.Default).GetAsync(url, cancellationToken);
    }
}

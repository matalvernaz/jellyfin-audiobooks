#nullable disable

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Finds a podcast's artwork, from Apple's catalogue or from the feed itself.
    /// </summary>
    /// <remarks>
    /// Only for a podcast whose feed or catalogue id is already settled, so the
    /// matching judgement is made once, in <see cref="PodcastFeedProvider"/>,
    /// and not repeated here with a second chance to get it wrong. Runs after
    /// the local providers: a <c>folder.jpg</c> the downloader placed is the
    /// art the podcast actually shipped with.
    /// </remarks>
    public class PodcastFeedImageProvider : IRemoteImageProvider, IHasOrder
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ItunesPodcastCatalogue _catalogue;
        private readonly PodcastFeedClient _feeds;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFeedImageProvider"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public PodcastFeedImageProvider(IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
        {
            _httpClientFactory = httpClientFactory;
            _catalogue = new ItunesPodcastCatalogue(httpClientFactory, loggerFactory.CreateLogger<ItunesPodcastCatalogue>());
            _feeds = new PodcastFeedClient(httpClientFactory, loggerFactory.CreateLogger<PodcastFeedClient>());
        }

        /// <inheritdoc />
        public string Name => "Podcast feed";

        /// <inheritdoc />
        public int Order => 3;

        /// <inheritdoc />
        public bool Supports(BaseItem item) => item is Podcast;

        /// <inheritdoc />
        public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

        /// <inheritdoc />
        public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(item);

            var images = new List<RemoteImageInfo>();

            if (item.TryGetProviderId(PodcastFeedProvider.ItunesProviderKey, out var itunesId))
            {
                var listing = await _catalogue.LookupAsync(itunesId, cancellationToken).ConfigureAwait(false);
                var url = listing?.ArtworkUrl600 ?? listing?.ArtworkUrl100;
                if (!string.IsNullOrWhiteSpace(url))
                {
                    images.Add(new RemoteImageInfo
                    {
                        ProviderName = Name,
                        Url = url,
                        ThumbnailUrl = listing.ArtworkUrl100,
                        Type = ImageType.Primary
                    });
                }
            }

            if (item.TryGetProviderId(PodcastFeedProvider.FeedProviderKey, out var feedUrl))
            {
                var feed = await _feeds.GetAsync(feedUrl, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(feed?.ImageUrl))
                {
                    images.Add(new RemoteImageInfo
                    {
                        ProviderName = Name,
                        Url = feed.ImageUrl,
                        Type = ImageType.Primary
                    });
                }
            }

            return images;
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            return _httpClientFactory.CreateClient(NamedClient.Podcasts).GetAsync(new Uri(url), cancellationToken);
        }
    }
}

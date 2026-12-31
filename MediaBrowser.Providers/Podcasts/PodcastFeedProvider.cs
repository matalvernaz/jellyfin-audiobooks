#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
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

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Fills in a <see cref="Podcast"/> from its own RSS feed, found through Apple's catalogue when nothing names it.
    /// </summary>
    /// <remarks>
    /// Two identifiers, and the feed is the one that matters. A podcast that
    /// already carries its feed address is read from the feed and nothing is
    /// searched. One that carries only Apple's id is looked up for its feed.
    /// One that carries neither is searched by exact title (see
    /// <see cref="PodcastTitleMatch"/>) and, if found, has both written back
    /// so it is never searched again.
    ///
    /// The genre "Podcasts" that Apple puts on everything is dropped; the
    /// feed's own categories, when it has them, are preferred to Apple's.
    /// </remarks>
    public class PodcastFeedProvider : IRemoteMetadataProvider<Podcast, PodcastInfo>, IHasOrder
    {
        /// <summary>
        /// The provider id a feed address is stored under.
        /// </summary>
        public const string FeedProviderKey = Podcast.FeedProviderId;

        /// <summary>
        /// The provider id Apple's collection id is stored under.
        /// </summary>
        public const string ItunesProviderKey = "iTunes";

        /// <summary>
        /// The tag a serial podcast is given, so a client can offer oldest-first.
        /// </summary>
        public const string SerialTag = "Serial";

        /// <summary>
        /// The genre Apple files every podcast under, which says nothing.
        /// </summary>
        private const string EveryPodcastGenre = "Podcasts";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ItunesPodcastCatalogue _catalogue;
        private readonly PodcastFeedClient _feeds;
        private readonly ILogger<PodcastFeedProvider> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFeedProvider"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public PodcastFeedProvider(IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
        {
            _httpClientFactory = httpClientFactory;
            _logger = loggerFactory.CreateLogger<PodcastFeedProvider>();
            _catalogue = new ItunesPodcastCatalogue(httpClientFactory, loggerFactory.CreateLogger<ItunesPodcastCatalogue>());
            _feeds = new PodcastFeedClient(httpClientFactory, loggerFactory.CreateLogger<PodcastFeedClient>());
        }

        /// <inheritdoc />
        public string Name => "Podcast feed";

        /// <inheritdoc />
        public int Order => 1;

        /// <inheritdoc />
        public async Task<MetadataResult<Podcast>> GetMetadata(PodcastInfo info, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(info);

            var result = new MetadataResult<Podcast> { HasMetadata = false };

            info.TryGetProviderId(FeedProviderKey, out var feedUrl);
            info.TryGetProviderId(ItunesProviderKey, out var itunesId);
            var queriedById = !string.IsNullOrWhiteSpace(feedUrl) || !string.IsNullOrWhiteSpace(itunesId);

            ItunesPodcast listing = null;
            if (!string.IsNullOrWhiteSpace(itunesId))
            {
                listing = await _catalogue.LookupAsync(itunesId, cancellationToken).ConfigureAwait(false);
                feedUrl = string.IsNullOrWhiteSpace(feedUrl) ? listing?.FeedUrl : feedUrl;
            }

            if (string.IsNullOrWhiteSpace(feedUrl) && !string.IsNullOrWhiteSpace(info.Name))
            {
                var hits = await _catalogue.SearchAsync(info.Name, cancellationToken).ConfigureAwait(false);
                listing = PodcastTitleMatch.Choose(info.Name, hits);
                feedUrl = listing?.FeedUrl;
                if (listing is null)
                {
                    _logger.LogInformation(
                        "No catalogue listing has exactly the title {Name}; {Count} offered, none taken",
                        info.Name,
                        hits.Count);
                }
                else
                {
                    _logger.LogInformation(
                        "Podcast {Name} matched to {Listing} ({Id}) among {Count} listings",
                        info.Name,
                        listing.CollectionName,
                        listing.CollectionId,
                        hits.Count);
                }
            }

            if (string.IsNullOrWhiteSpace(feedUrl) && listing is null)
            {
                return result;
            }

            var feed = string.IsNullOrWhiteSpace(feedUrl)
                ? null
                : await _feeds.GetAsync(feedUrl, cancellationToken).ConfigureAwait(false);
            if (feed is null && listing is null)
            {
                return result;
            }

            result.Item = Build(feed, listing, feedUrl);
            result.HasMetadata = true;
            result.QueriedById = queriedById;
            return result;
        }

        /// <inheritdoc />
        public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(PodcastInfo searchInfo, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(searchInfo);

            var results = new List<RemoteSearchResult>();
            if (searchInfo.TryGetProviderId(ItunesProviderKey, out var itunesId))
            {
                var found = await _catalogue.LookupAsync(itunesId, cancellationToken).ConfigureAwait(false);
                if (found is not null)
                {
                    results.Add(ToSearchResult(found));
                }

                return results;
            }

            // Every hit, not only the exact one: this is the list a person
            // chooses from when identifying by hand, and the reason they are
            // doing it by hand is usually that the exact rule refused.
            foreach (var hit in await _catalogue.SearchAsync(searchInfo.Name, cancellationToken).ConfigureAwait(false))
            {
                results.Add(ToSearchResult(hit));
            }

            return results;
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            return _httpClientFactory.CreateClient(NamedClient.Podcasts).GetAsync(new Uri(url), cancellationToken);
        }

        /// <summary>
        /// A podcast built from what its feed says, filled in from the catalogue where the feed is silent.
        /// </summary>
        /// <param name="feed">The parsed feed, or null when only the catalogue answered.</param>
        /// <param name="listing">The catalogue's listing, or null when only the feed was known.</param>
        /// <param name="feedUrl">The feed's address, or null.</param>
        /// <returns>The item the metadata service merges into the library's.</returns>
        internal static Podcast Build(PodcastFeed feed, ItunesPodcast listing, string feedUrl)
        {
            var item = new Podcast();

            // The folder keeps its name. It is what the person who made it calls
            // the show, the name every pointer to it already uses, and the one thing
            // a catalogue can only match, never improve ("EOS 10" for "Eos 10",
            // "Dear Bastard!" for "Dear Bastard"). The feed's own spelling is kept
            // as the original title.
            var title = feed?.Title ?? listing?.CollectionName;
            if (!string.IsNullOrWhiteSpace(title))
            {
                item.OriginalTitle = title.Trim();
            }

            if (!string.IsNullOrWhiteSpace(feed?.Description))
            {
                item.Overview = feed.Description;
            }

            var author = feed?.Author ?? listing?.ArtistName;
            if (!string.IsNullOrWhiteSpace(author))
            {
                item.AddStudio(author);
            }

            var genres = feed?.Categories is { Count: > 0 }
                ? feed.Categories
                : listing?.Genres ?? Array.Empty<string>();
            foreach (var genre in genres)
            {
                if (!string.IsNullOrWhiteSpace(genre)
                    && !string.Equals(genre, EveryPodcastGenre, StringComparison.OrdinalIgnoreCase))
                {
                    item.AddGenre(genre);
                }
            }

            var began = feed?.EarliestEpisode;
            if (began.HasValue)
            {
                item.PremiereDate = began.Value;
                item.ProductionYear = began.Value.Year;
            }

            if (!string.IsNullOrWhiteSpace(feed?.Link))
            {
                item.HomePageUrl = feed.Link;
            }

            if (feed?.IsSerial == true)
            {
                item.AddTag(SerialTag);
            }

            if (!string.IsNullOrWhiteSpace(feedUrl))
            {
                item.SetProviderId(FeedProviderKey, feedUrl);
            }

            if (listing is not null)
            {
                item.SetProviderId(ItunesProviderKey, listing.CollectionId.ToString(CultureInfo.InvariantCulture));
            }

            return item;
        }

        private RemoteSearchResult ToSearchResult(ItunesPodcast listing)
        {
            var result = new RemoteSearchResult
            {
                Name = listing.CollectionName,
                ImageUrl = listing.ArtworkUrl600 ?? listing.ArtworkUrl100,
                SearchProviderName = Name,
                Overview = Describe(listing)
            };
            result.SetProviderId(ItunesProviderKey, listing.CollectionId.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(listing.FeedUrl))
            {
                result.SetProviderId(FeedProviderKey, listing.FeedUrl);
            }

            if (DateTime.TryParse(listing.ReleaseDate, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var released))
            {
                result.PremiereDate = released;
                result.ProductionYear = released.Year;
            }

            return result;
        }

        private static string Describe(ItunesPodcast listing)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(listing.ArtistName))
            {
                parts.Add("By " + listing.ArtistName + ".");
            }

            var genres = (listing.Genres ?? Array.Empty<string>())
                .Where(genre => !string.Equals(genre, EveryPodcastGenre, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (genres.Count > 0)
            {
                parts.Add(string.Join(", ", genres) + ".");
            }

            if (listing.TrackCount is > 0)
            {
                parts.Add(listing.TrackCount.Value.ToString(CultureInfo.InvariantCulture) + " episodes.");
            }

            return parts.Count == 0 ? null : string.Join(' ', parts);
        }
    }
}

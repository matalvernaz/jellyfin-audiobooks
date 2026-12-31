using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Dates, numbers, titles and describes a podcast episode from its podcast's feed.
    /// </summary>
    /// <remarks>
    /// Runs for every audio item, because episodes share the song metadata service,
    /// and does nothing unless the lookup is a <see cref="PodcastEpisodeInfo"/> whose
    /// podcast has a feed. The feed is the one source that knows when an episode came
    /// out, which the tags almost never do, so what it says replaces what the file's
    /// tags and name said (see <see cref="MediaBrowser.Providers.MediaInfo.AudioFileProber"/>).
    /// Episodes the feed no longer lists keep what the file gave them. An episode
    /// that already carries a feed entry's id is that entry, looked up before any
    /// name is compared. Per-episode artwork is deliberately not fetched: one
    /// image per podcast is enough, and a thousand more downloads per library
    /// are not.
    ///
    /// Also an <see cref="IMetadataProvider{PodcastEpisode}"/>, which does nothing
    /// but put it on the list of fetchers a library offers for episodes: that list
    /// is built per item type, and a library whose episode fetchers list is empty
    /// runs none. (Found on a rehearsal: every episode unmatched, no log line.)
    /// </remarks>
    public class PodcastEpisodeFeedProvider : IRemoteMetadataProvider<Audio, SongInfo>, IMetadataProvider<PodcastEpisode>, IHasOrder, IHasItemChangeMonitor
    {
        /// <summary>
        /// The provider id under which an episode keeps the feed entry it was matched to.
        /// </summary>
        public const string EpisodeProviderKey = "PodcastFeedEpisode";

        private static readonly ConditionalWeakTable<PodcastFeed, PodcastEpisodeMatch> _indexes = new();

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<PodcastEpisodeFeedProvider> _logger;
        private readonly PodcastFeedClient _feeds;
        private readonly ILibraryManager _libraryManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastEpisodeFeedProvider"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        /// <param name="libraryManager">The library, asked which files already are an entry.</param>
        public PodcastEpisodeFeedProvider(IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory, ILibraryManager libraryManager)
        {
            _libraryManager = libraryManager;
            ArgumentNullException.ThrowIfNull(loggerFactory);

            _httpClientFactory = httpClientFactory;
            _logger = loggerFactory.CreateLogger<PodcastEpisodeFeedProvider>();
            _feeds = new PodcastFeedClient(httpClientFactory, loggerFactory.CreateLogger<PodcastFeedClient>());
        }

        /// <inheritdoc />
        public string Name => "Podcast Feed";

        /// <inheritdoc />
        public int Order => 1;

        /// <inheritdoc />
        public async Task<MetadataResult<Audio>> GetMetadata(SongInfo info, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(info);

            var result = new MetadataResult<Audio> { HasMetadata = false };
            if (info is not PodcastEpisodeInfo episodeInfo || string.IsNullOrWhiteSpace(episodeInfo.FeedUrl))
            {
                return result;
            }

            var feed = await _feeds.GetAsync(episodeInfo.FeedUrl, cancellationToken).ConfigureAwait(false);
            if (feed is null || feed.Episodes.Count == 0)
            {
                return result;
            }

            var index = _indexes.GetValue(feed, listed => new PodcastEpisodeMatch(listed.Episodes, episodeInfo.PodcastName));
            var stem = Path.GetFileNameWithoutExtension(info.Path);

            // The entry the episode was matched to before, or that the fetcher
            // downloaded it as, outranks its name: a title two entries share
            // ("Trailer") is not evidence either way, and an episode somebody
            // identified by hand keeps its identity through a refresh.
            var episode = index.ById(episodeInfo.GetProviderId(EpisodeProviderKey))
                ?? index.Find(stem, info.Name, entry => IsAnotherFilesEntry(entry, info.Path));
            if (episode is null)
            {
                _logger.LogDebug("No entry in the feed of {Podcast} is {File}", episodeInfo.PodcastName, stem);
                return result;
            }

            result.Item = Build(episode, episodeInfo);
            result.HasMetadata = true;
            return result;
        }

        /// <inheritdoc />
        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SongInfo searchInfo, CancellationToken cancellationToken)
        {
            return Task.FromResult(Enumerable.Empty<RemoteSearchResult>());
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            return _httpClientFactory.CreateClient(NamedClient.Podcasts).GetAsync(new Uri(url), cancellationToken);
        }

        /// <inheritdoc />
        /// <remarks>
        /// An episode that has never been matched is worth another look whenever its
        /// podcast has learned something since the episode was last refreshed: that is
        /// when a podcast identified after its files were scanned gets them dated.
        /// </remarks>
        public bool HasChanged(BaseItem item, IDirectoryService directoryService)
        {
            if (item is not PodcastEpisode episode || episode.HasProviderId(EpisodeProviderKey))
            {
                return false;
            }

            var podcast = episode.PodcastEntity;
            if (podcast is null || string.IsNullOrWhiteSpace(podcast.FeedUrl))
            {
                return false;
            }

            return episode.DateLastRefreshed < podcast.DateLastRefreshed;
        }

        /// <summary>
        /// An episode as its feed entry describes it, with the file's own facts kept where the entry is silent.
        /// </summary>
        /// <param name="episode">The feed entry.</param>
        /// <param name="info">What the file already said: its name, number, season and year, as the probe read them.</param>
        /// <returns>The item the metadata service merges over the library's.</returns>
        /// <remarks>
        /// The fallbacks are copied in rather than left null because a refresh that
        /// replaces all metadata does not fill gaps from the old item: a null here
        /// would erase the number the file name gave.
        /// </remarks>
        internal static PodcastEpisode Build(PodcastFeedEpisode episode, SongInfo info)
        {
            var item = new PodcastEpisode
            {
                Name = string.IsNullOrWhiteSpace(episode.Title) ? info.Name : episode.Title.Trim(),
                IndexNumber = episode.EpisodeNumber ?? info.IndexNumber,
                ParentIndexNumber = episode.SeasonNumber ?? info.ParentIndexNumber,
                PremiereDate = episode.PublishedAt ?? info.PremiereDate,
                ProductionYear = episode.PublishedAt?.Year ?? info.Year
            };

            if (!string.IsNullOrWhiteSpace(episode.Description))
            {
                item.Overview = episode.Description;
            }

            var id = string.IsNullOrWhiteSpace(episode.Guid) ? episode.EnclosureUrl : episode.Guid;
            if (!string.IsNullOrWhiteSpace(id))
            {
                item.SetProviderId(EpisodeProviderKey, id.Trim());
            }

            return item;
        }

        /// <summary>
        /// Whether a file other than this one already is an entry.
        /// </summary>
        /// <param name="entry">The entry a title fits.</param>
        /// <param name="path">This file's path.</param>
        /// <returns>True when another episode the library holds was matched to the entry and its file is still there.</returns>
        /// <remarks>
        /// A file still there, not just an item: a file renamed or moved leaves
        /// its old item behind until the scan that finds the new one is done,
        /// and the old item must not keep the new file from its own entry.
        /// </remarks>
        internal bool IsAnotherFilesEntry(PodcastFeedEpisode entry, string? path)
        {
            if (entry.Key is not { } id)
            {
                return false;
            }

            var holders = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.PodcastEpisode],
                Recursive = true,
                HasAnyProviderId = new Dictionary<string, string> { [EpisodeProviderKey] = id },
            });
            return holders.Any(item => !string.Equals(item.Path, path, StringComparison.Ordinal) && File.Exists(item.Path));
        }
    }
}

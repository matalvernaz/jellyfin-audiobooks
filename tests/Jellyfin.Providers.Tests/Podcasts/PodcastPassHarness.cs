using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A whole fetch pass over a real folder: the feed and its audio served from memory, the
    /// podcast's episodes as the library would list them, the order as the configuration holds it.
    /// </summary>
    /// <remarks>
    /// What the library does between passes is played here by hand: a file the pass downloaded
    /// is taken in (as the scan does, matched to its entry by title) the first time the fetcher
    /// looks it up, and <see cref="Delete"/> removes a file and its episode, as deleting it from
    /// the app or over the network share and a scan would.
    /// </remarks>
    internal sealed partial class PodcastPassHarness : IDisposable
    {
        private readonly string _root;
        private readonly List<BaseItem> _children = new();
        private readonly object _childrenLock = new();

        public PodcastPassHarness(int entries, DateTime firstDate, DateTime? subscribedAt = null)
        {
            _root = Path.Combine(Path.GetTempPath(), "podfetch-pass-" + Guid.NewGuid().ToString("N"));
            Folder = Path.Combine(_root, "Show");
            Directory.CreateDirectory(Folder);
            Url = "https://feeds.example.invalid/" + Guid.NewGuid().ToString("N") + ".xml";
            Entries = Enumerable.Range(1, entries)
                .Select(n => new PodcastFeedEpisode
                {
                    Title = "Episode " + n.ToString(CultureInfo.InvariantCulture),
                    Guid = "g" + n.ToString(CultureInfo.InvariantCulture),
                    EnclosureUrl = "https://audio.example.invalid/" + Guid.NewGuid().ToString("N") + "/g" + n.ToString(CultureInfo.InvariantCulture) + ".mp3",
                    PublishedAt = firstDate.AddDays(n - 1)
                })
                .ToList();

            Podcast = new QuietPodcast(_children) { Id = Guid.NewGuid(), Name = "Show", Path = Folder, PreferredMetadataLanguage = "en" };
            Podcast.SetProviderId(Podcast.FeedProviderId, Url);
            var order = new PodcastSubscription { FeedUrl = Url, ItemId = Podcast.Id, Subscribed = true, SubscribedAt = subscribedAt ?? firstDate.AddDays(-1) };
            Configuration = new PodcastFetchConfiguration { Subscriptions = new[] { order }, DownloadsAtOnce = 1 };

            var configuration = new Mock<IServerConfigurationManager>();
            configuration.Setup(x => x.GetConfiguration(PodcastFetchConfigurationStore.Key)).Returns(() => Configuration);
            Library = new Mock<ILibraryManager>();
            Library.Setup(x => x.FindByPath(It.IsAny<string>(), It.IsAny<bool?>())).Returns<string, bool?>((path, _) => TakeIn(path));
            Library.Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(() => Episodes.Cast<BaseItem>().ToList());

            Host = new FeedHost(this);
            var http = new Mock<IHttpClientFactory>();
            http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(Host, false));

            Fetcher = new PodcastFetcher(
                Library.Object,
                Mock.Of<ILibraryMonitor>(),
                Mock.Of<IProviderManager>(),
                Mock.Of<IFileSystem>(),
                configuration.Object,
                new NamingOptions(),
                Mock.Of<ILyricManager>(),
                Mock.Of<IChapterManager>(),
                Mock.Of<IUserManager>(),
                Mock.Of<IUserDataManager>(),
                Push,
                http.Object,
                NullLoggerFactory.Instance);
        }

        public string Folder { get; }

        public string Url { get; }

        public List<PodcastFeedEpisode> Entries { get; }

        public Podcast Podcast { get; }

        public PodcastSubscription Order => Configuration.Subscriptions.Single();

        public PodcastFetchConfiguration Configuration { get; }

        public Mock<ILibraryManager> Library { get; }

        public FeedHost Host { get; }

        /// <summary>Gets the notifications the passes asked for.</summary>
        public RecordingPush Push { get; } = new();

        public PodcastFetcher Fetcher { get; }

        /// <summary>Gets the podcast's episodes as the library lists them now.</summary>
        public IReadOnlyList<PodcastEpisode> Episodes
        {
            get
            {
                lock (_childrenLock)
                {
                    return _children.OfType<PodcastEpisode>().ToList();
                }
            }
        }

        /// <summary>Gets the names of the audio files in the folder now.</summary>
        public IReadOnlyList<string> Files => Directory.EnumerateFiles(Folder, "*.mp3").Select(file => Path.GetFileNameWithoutExtension(file)).Order(StringComparer.Ordinal).ToList();

        /// <summary>Puts episode <paramref name="n"/> in the folder and the library, as if it had always been there.</summary>
        public PodcastEpisode Hold(int n)
        {
            var entry = Entries[n - 1];
            var path = Path.Combine(Folder, entry.Title + ".mp3");
            File.WriteAllBytes(path, FeedHost.Audio);
            return TakeIn(path)!;
        }

        /// <summary>Deletes episode <paramref name="n"/>'s file, and its episode from the library.</summary>
        public void Delete(int n)
        {
            var entry = Entries[n - 1];
            lock (_childrenLock)
            {
                foreach (var episode in _children.OfType<PodcastEpisode>().Where(episode => episode.GetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey) == entry.Guid).ToList())
                {
                    File.Delete(episode.Path);
                    _children.Remove(episode);
                }
            }
        }

        public Task PassAsync() => Fetcher.FetchAsync(Podcast, CancellationToken.None);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch (IOException)
            {
            }
        }

        [GeneratedRegex(@"^\d{4}-\d{2}-\d{2} - ")]
        private static partial Regex DatePrefix();

        /// <summary>The library's episode for a file: taken in the first time it is asked for, matched to its entry by title as the scan does.</summary>
        private PodcastEpisode? TakeIn(string path)
        {
            lock (_childrenLock)
            {
                var known = _children.OfType<PodcastEpisode>().FirstOrDefault(episode => episode.Path == path);
                if (known is not null || !File.Exists(path))
                {
                    return known;
                }

                // A folder of fewer than three files names new ones by date
                // ("2026-09-03 - Episode 3"); the scan reads the title after the date.
                var stem = Path.GetFileNameWithoutExtension(path);
                var title = DatePrefix().Replace(stem, string.Empty);
                var matched = Entries.FirstOrDefault(entry => entry.Title == title)
                    ?? throw new InvalidOperationException("The harness has no entry titled like the file " + stem + ".");
                var episode = new PodcastEpisode { Id = Guid.NewGuid(), Name = title, Path = path, RunTimeTicks = TimeSpan.FromMinutes(30).Ticks };
                episode.SetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey, matched.Guid);

                _children.Add(episode);
                return episode;
            }
        }

        /// <summary>A podcast whose folder is never read by the library itself: the harness plays the library, and its episodes are the harness's list.</summary>
        private sealed class QuietPodcast : Podcast
        {
            private readonly List<BaseItem> _items;

            public QuietPodcast(List<BaseItem> items)
            {
                _items = items;
            }

            public override IEnumerable<BaseItem> Children
            {
                get => _items;
                set
                {
                    // A read of the folder clears the cached children; here nothing reads it.
                }
            }

            protected override Task ValidateChildrenInternal(IProgress<double> progress, bool recursive, bool refreshChildMetadata, bool allowRemoveRoot, MetadataRefreshOptions refreshOptions, IDirectoryService directoryService, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }

        /// <summary>Records what the fetcher asks the notifications to announce; can be made to fail.</summary>
        internal sealed class RecordingPush : IPodcastPush
        {
            /// <summary>Gets each announcement: the podcast and its episodes.</summary>
            public ConcurrentQueue<(Guid PodcastId, IReadOnlyList<PodcastNewEpisode> Episodes)> Announced { get; } = new();

            /// <summary>Gets or sets a value indicating whether announcing throws, as a broken sender might.</summary>
            public bool Throws { get; set; }

            /// <summary>Gets or sets what announcing waits for once it has recorded the announcement, as Apple being slow would; null for nothing.</summary>
            public Task? Slow { get; set; }

            /// <summary>Gets the shows forgotten, as a removal forgets them.</summary>
            public ConcurrentQueue<Guid> Forgotten { get; } = new();

            public bool IsAvailable => true;

            public void ForgetShow(Guid podcastId) => Forgotten.Enqueue(podcastId);

            public void RegisterDevice(Guid userId, string token, string environment, string? deviceName)
            {
            }

            public void RemoveDevice(Guid userId, string token)
            {
            }

            public bool IsNotifying(Guid userId, Guid podcastId) => false;

            public IReadOnlyList<Guid> ShowsOf(Guid userId) => [];

            public void SetNotifying(Guid userId, Guid podcastId, bool notify)
            {
            }

            public Task<MediaBrowser.Model.Podcasts.PodcastPushTestResult> SendTestAsync(Guid userId, CancellationToken cancellationToken)
                => Task.FromResult(new MediaBrowser.Model.Podcasts.PodcastPushTestResult());

            public Task<MediaBrowser.Model.Podcasts.PushNoticeResult?> NotifyUserAsync(Guid userId, MediaBrowser.Model.Podcasts.PushNotice notice, CancellationToken cancellationToken)
                => Task.FromResult<MediaBrowser.Model.Podcasts.PushNoticeResult?>(new MediaBrowser.Model.Podcasts.PushNoticeResult());

            public Task<MediaBrowser.Model.Podcasts.PushNoticeResult?> SendItemNoticeAsync(Guid userId, ItemNotice notice, CancellationToken cancellationToken)
                => Task.FromResult<MediaBrowser.Model.Podcasts.PushNoticeResult?>(new MediaBrowser.Model.Podcasts.PushNoticeResult());

            public Task<bool> SendConversionNoticeAsync(Guid userId, string token, MediaBrowser.Model.Conversions.ConversionNotice notice, CancellationToken cancellationToken)
                => Task.FromResult(false);

            public Task AnnounceAsync(Podcast podcast, IReadOnlyList<PodcastNewEpisode> episodes, CancellationToken cancellationToken)
            {
                Announced.Enqueue((podcast.Id, episodes));
                if (Throws)
                {
                    return Task.FromException(new HttpRequestException("the sender broke"));
                }

                return Slow ?? Task.CompletedTask;
            }
        }

        /// <summary>The feed and its audio, and every audio address asked for.</summary>
        internal sealed class FeedHost : HttpMessageHandler
        {
            /// <summary>Gets the bytes of every episode: past the smallest an episode can be, and no web page.</summary>
            public static readonly byte[] Audio = Enumerable.Repeat((byte)0xFF, 20_000).ToArray();

            private readonly PodcastPassHarness _harness;

            public FeedHost(PodcastPassHarness harness)
            {
                _harness = harness;
            }

            /// <summary>Gets the entries whose audio was asked for, in the order asked.</summary>
            public ConcurrentQueue<string> Downloads { get; } = new();

            /// <summary>Gets the entries whose audio address answers 404, as a freshly published episode's sometimes does.</summary>
            public ConcurrentDictionary<string, bool> Missing { get; } = new(StringComparer.Ordinal);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri!.ToString();
                if (url == _harness.Url)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Rss(), Encoding.UTF8, "application/rss+xml"), RequestMessage = request });
                }

                var entry = _harness.Entries.FirstOrDefault(candidate => candidate.EnclosureUrl == url);
                if (entry is null)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
                }

                Downloads.Enqueue(entry.Guid);
                if (Missing.ContainsKey(entry.Guid))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
                }

                var content = new ByteArrayContent(Audio);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mpeg");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
            }

            private string Rss()
            {
                var rss = new StringBuilder("<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Show</title>");
                foreach (var entry in _harness.Entries)
                {
                    rss.Append(CultureInfo.InvariantCulture, $"<item><title>{entry.Title}</title><guid>{entry.Guid}</guid><pubDate>{entry.PublishedAt!.Value.ToString("r", CultureInfo.InvariantCulture)}</pubDate>")
                        .Append(CultureInfo.InvariantCulture, $"<enclosure url=\"{entry.EnclosureUrl}\" type=\"audio/mpeg\" length=\"{Audio.Length}\"/></item>");
                }

                return rss.Append("</channel></rss>").ToString();
            }
        }
    }
}

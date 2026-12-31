using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Database.Implementations.Entities;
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
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// An episode asked for with an API key (a script, an administrator's tool, the
    /// ask-by-name call) has no listener whose play state it could wait on. Until
    /// 2026-10-09 such an ask kept nothing: on a podcast keeping its newest few, an old
    /// episode asked for that way was fetched, and the next keep pass removed it before
    /// anybody could play it. It now stays until anyone has played it to the end, or its
    /// entry has left every feed.
    /// </summary>
    public class PodcastApiKeyAskTests
    {
        private static readonly DateTime _day1 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        [Fact]
        public async Task AnOldEpisodeAskedForWithAnApiKeyStaysUntilAnyoneHasPlayedIt()
        {
            using var server = new Server(entries: 5, keep: 1);

            await server.Fetcher.AskForAsync(server.Podcast, new[] { new PodcastWantedEntry { Id = "g2" } }, Guid.Empty, true, TestContext.Current.CancellationToken);
            server.Fetch("g2");
            server.Keep();

            Assert.Empty(server.Removed);
            var ask = Assert.Single(server.Asks);
            Assert.Equal("g2", ask.EntryId);
            Assert.Equal(Guid.Empty, ask.AskedBy);

            // Somebody, anybody, plays it to the end: it goes like any other old episode.
            server.Played.Add((server.Bob.Id, "g2"));
            server.Keep();

            Assert.Equal(new[] { "g2" }, server.Removed);
            Assert.Empty(server.Asks);
        }

        [Fact]
        public async Task AnEpisodeAskedForWithAnApiKeyStaysPassAfterPassWhileNobodyHasPlayedIt()
        {
            using var server = new Server(entries: 5, keep: 1);

            await server.Fetcher.AskForAsync(server.Podcast, new[] { new PodcastWantedEntry { Id = "g2" } }, Guid.Empty, true, TestContext.Current.CancellationToken);
            server.Fetch("g2");
            server.Keep();
            server.Keep();

            Assert.Empty(server.Removed);
            Assert.Single(server.Asks);
        }

        [Fact]
        public async Task AnApiKeyAskForAnEntryThatLeftEveryFeedIsForgottenAndKeepApplies()
        {
            using var server = new Server(entries: 5, keep: 1);

            await server.Fetcher.AskForAsync(server.Podcast, new[] { new PodcastWantedEntry { Id = "g2" } }, Guid.Empty, true, TestContext.Current.CancellationToken);
            server.Fetch("g2");
            server.Keep(server.Entries.Where(entry => entry.Guid != "g2").ToList());

            Assert.Equal(new[] { "g2" }, server.Removed);
            Assert.Empty(server.Asks);
        }

        /// <summary>An API key asking again for what a listener asked for leaves the listener's ask theirs.</summary>
        [Fact]
        public async Task AListenersAskStillWaitsForThatListener()
        {
            using var server = new Server(entries: 5, keep: 1);

            await server.Fetcher.AskForAsync(server.Podcast, new[] { new PodcastWantedEntry { Id = "g2" } }, server.Alice.Id, false, TestContext.Current.CancellationToken);
            await server.Fetcher.AskForAsync(server.Podcast, new[] { new PodcastWantedEntry { Id = "g2" } }, Guid.Empty, true, TestContext.Current.CancellationToken);
            server.Fetch("g2");
            server.Played.Add((server.Bob.Id, "g2"));
            server.Keep();

            Assert.Empty(server.Removed);

            server.Played.Add((server.Alice.Id, "g2"));
            server.Keep();

            Assert.Equal(new[] { "g2" }, server.Removed);
            Assert.Empty(server.Asks);
        }

        /// <summary>
        /// The library, the order and the listeners the fetcher sees, and what it removed.
        /// </summary>
        private sealed class Server : IDisposable
        {
            private readonly FeedHost _host;

            public Server(int entries, int keep)
            {
                Url = "https://feeds.example.invalid/" + Guid.NewGuid().ToString("N") + ".xml";
                Entries = Enumerable.Range(1, entries)
                    .Select(n => new PodcastFeedEpisode { Title = "Episode " + n, Guid = "g" + n, EnclosureUrl = "https://audio.example.invalid/g" + n + ".mp3", PublishedAt = _day1.AddDays(n) })
                    .ToList();
                Podcast = new Podcast { Id = Guid.NewGuid(), Name = "Asktest" };
                Podcast.SetProviderId(Podcast.FeedProviderId, Url);
                Order = new PodcastSubscription { FeedUrl = Url, ItemId = Podcast.Id, Subscribed = true, Keep = keep, Fetched = new[] { "g" + entries } };
                Configuration = new PodcastFetchConfiguration { Subscriptions = new[] { Order } };
                Alice = new User("alice", "auth-provider", "reset-provider");
                Bob = new User("bob", "auth-provider", "reset-provider");
                Library.Add(Episode("g" + entries));

                var configuration = new Mock<IServerConfigurationManager>();
                configuration.Setup(x => x.GetConfiguration(PodcastFetchConfigurationStore.Key)).Returns(() => Configuration);
                var library = new Mock<ILibraryManager>();
                library.Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(() => Library.Cast<BaseItem>().ToList());
                library.Setup(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>(), It.IsAny<bool>()))
                    .Callback<BaseItem, DeleteOptions, bool>((item, _, _) =>
                    {
                        Removed.Add(item.Name);
                        Library.RemoveAll(episode => episode.Id.Equals(item.Id));
                    });
                var users = new Mock<IUserManager>();
                users.Setup(x => x.GetUsers()).Returns(() => new[] { Alice, Bob });
                users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => new[] { Alice, Bob }.FirstOrDefault(user => user.Id.Equals(id)));
                var userData = new Mock<IUserDataManager>();
                userData.Setup(x => x.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
                    .Returns<User, BaseItem>((user, item) => new UserItemData { Key = item.Id.ToString("N", CultureInfo.InvariantCulture), Played = Played.Contains((user.Id, item.Name)) });

                _host = new FeedHost(Rss(Entries));
                var http = new Mock<IHttpClientFactory>();
                http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_host, false));

                Fetcher = new PodcastFetcher(
                    library.Object,
                    Mock.Of<ILibraryMonitor>(),
                    Mock.Of<IProviderManager>(),
                    Mock.Of<IFileSystem>(),
                    configuration.Object,
                    new NamingOptions(),
                    Mock.Of<ILyricManager>(),
                    Mock.Of<IChapterManager>(),
                    users.Object,
                    userData.Object,
                    Mock.Of<IPodcastPush>(),
                    http.Object,
                    NullLoggerFactory.Instance);
            }

            public string Url { get; }

            public List<PodcastFeedEpisode> Entries { get; }

            public Podcast Podcast { get; }

            public PodcastSubscription Order { get; }

            public PodcastFetchConfiguration Configuration { get; }

            public User Alice { get; }

            public User Bob { get; }

            public PodcastFetcher Fetcher { get; }

            public List<PodcastEpisode> Library { get; } = new();

            public List<string> Removed { get; } = new();

            /// <summary>Gets who has played which episode (by its entry id) to the end.</summary>
            public HashSet<(Guid User, string Episode)> Played { get; } = new();

            /// <summary>Gets the stored order's requests: who asked for which entry.</summary>
            public PodcastAsk[] Asks => Configuration.Subscriptions.Single().Asks ?? Array.Empty<PodcastAsk>();

            public static PodcastEpisode Episode(string entryId)
            {
                var episode = new PodcastEpisode { Id = Guid.NewGuid(), Name = entryId, Path = "/podcasts/Asktest/" + entryId + ".mp3" };
                episode.SetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey, entryId);
                return episode;
            }

            /// <summary>What a fetch pass does with an entry asked for: downloads it, and remembers it as its own.</summary>
            public void Fetch(string entryId)
            {
                Library.Add(Episode(entryId));
                Order.Fetched = (Order.Fetched ?? Array.Empty<string>()).Append(entryId).ToArray();
                Order.Wanted = (Order.Wanted ?? Array.Empty<PodcastWantedEntry>()).Where(wanted => wanted.Id != entryId).ToArray();
            }

            /// <summary>The keep pass the fetch pass ends with, over the feed as <paramref name="entries"/> lists it.</summary>
            public void Keep(IReadOnlyList<PodcastFeedEpisode>? entries = null)
            {
                var sources = PodcastSources.Merge(new[] { (new PodcastFeedSource { Url = Url }, (PodcastFeed?)new PodcastFeed { Title = "Asktest", Episodes = (entries ?? Entries).ToList() }) }, "Asktest");
                var applyKeep = typeof(PodcastFetcher).GetMethod("ApplyKeep", BindingFlags.Instance | BindingFlags.NonPublic)!;
                applyKeep.Invoke(Fetcher, new object[] { Podcast, sources });
            }

            public void Dispose() => _host.Dispose();

            private static string Rss(IEnumerable<PodcastFeedEpisode> entries)
            {
                var rss = new StringBuilder("<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Asktest</title>");
                foreach (var entry in entries)
                {
                    rss.Append(CultureInfo.InvariantCulture, $"<item><title>{entry.Title}</title><guid>{entry.Guid}</guid><pubDate>{entry.PublishedAt!.Value.ToString("r", CultureInfo.InvariantCulture)}</pubDate>")
                        .Append(CultureInfo.InvariantCulture, $"<enclosure url=\"{entry.EnclosureUrl}\" type=\"audio/mpeg\" length=\"20000000\"/></item>");
                }

                return rss.Append("</channel></rss>").ToString();
            }
        }

        /// <summary>A feed host that answers every request with the feed.</summary>
        private sealed class FeedHost : HttpMessageHandler
        {
            private readonly string _rss;

            public FeedHost(string rss)
            {
                _rss = rss;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_rss, Encoding.UTF8, "application/rss+xml") });
        }
    }
}

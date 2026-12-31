using System;
using System.Net.Http;
using System.Threading.Tasks;
using Emby.Naming.Common;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A fetch asked for is a fetch run. On the rehearsal (2026-10-06) a pass
    /// with nothing to do finished before it was recorded as running, the
    /// finished pass stayed recorded, and every later request for that podcast
    /// did nothing until a restart.
    /// </summary>
    public class PodcastFetchSoonTests
    {
        private static PodcastFetcher Fetcher() => new(
            Mock.Of<ILibraryManager>(),
            Mock.Of<ILibraryMonitor>(),
            Mock.Of<IProviderManager>(),
            Mock.Of<IFileSystem>(),
            Mock.Of<IServerConfigurationManager>(),
            new NamingOptions(),
            Mock.Of<ILyricManager>(),
            Mock.Of<IChapterManager>(),
            Mock.Of<IUserManager>(),
            Mock.Of<IUserDataManager>(),
            Mock.Of<IPodcastPush>(),
            Mock.Of<IHttpClientFactory>(),
            NullLoggerFactory.Instance);

        [Fact]
        public async Task APassThatFinishesAtOnceIsNeverLeftRecordedAsRunning()
        {
            var fetcher = Fetcher();

            // A podcast with no feed: every pass returns the moment it starts,
            // the fastest a pass can be, which is what lost the race.
            var podcast = new Podcast { Id = Guid.NewGuid(), Name = "No Feed" };
            for (var round = 0; round < 20000; round++)
            {
                fetcher.FetchSoon(podcast);
                var pass = fetcher.InFlight(podcast.Id);
                if (pass is not null)
                {
                    await pass.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                }

                // Finished means cleared away, so the next request runs.
                for (var wait = 0; wait < 100 && fetcher.InFlight(podcast.Id) is not null; wait++)
                {
                    await Task.Delay(1, TestContext.Current.CancellationToken);
                }

                Assert.Null(fetcher.InFlight(podcast.Id));
            }
        }
    }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// B2 (podcast audit 2026-10-09) through a whole pass: the fetcher records how far the
    /// folder has been followed, and the next pass reads it back. Before, deleting the newest
    /// episode of a followed podcast (from the app, over the network share, by hand) lowered
    /// "the newest held", and the next pass downloaded it again.
    /// </summary>
    public class PodcastDeletedStaysGoneTests
    {
        private static readonly DateTime _day1 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        [Fact]
        public async Task TheNewestEpisodeDeletedIsNotFetchedAgainByTheNextPass()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: _day1);
            for (var n = 1; n <= 5; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();
            Assert.Equal(_day1.AddDays(4), show.Order.FollowedTo);

            show.Delete(5);
            await show.PassAsync();

            Assert.Empty(show.Host.Downloads);
            Assert.DoesNotContain("Episode 5", show.Files);
            Assert.Equal(_day1.AddDays(4), show.Order.FollowedTo);
        }

        /// <summary>What a pass fetched counts at once: deleted before the next pass, it stays gone too.</summary>
        [Fact]
        public async Task AnEpisodeFetchedAndDeletedBeforeTheNextPassStaysGone()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: _day1);
            for (var n = 1; n <= 3; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();
            Assert.Equal(new[] { "g4", "g5" }, show.Host.Downloads);
            Assert.Equal(_day1.AddDays(4), show.Order.FollowedTo);

            show.Delete(5);
            show.Delete(4);
            await show.PassAsync();

            Assert.Equal(new[] { "g4", "g5" }, show.Host.Downloads);
            Assert.Equal(new[] { "Episode 1", "Episode 2", "Episode 3" }, show.Files);
        }

        /// <summary>Asking for a deleted episode by name still brings it.</summary>
        [Fact]
        public async Task AnEpisodeDeletedComesBackWhenSomebodyAsksForIt()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: _day1);
            for (var n = 1; n <= 5; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();
            show.Delete(5);
            show.Order.Wanted = new[] { new MediaBrowser.Model.Podcasts.PodcastWantedEntry { Id = "g5" } };
            await show.PassAsync();

            Assert.Equal(new[] { "g5" }, show.Host.Downloads);
            Assert.Contains("Episode 5", show.Files);
        }

        [Fact]
        public async Task TheStatusSaysHowFarTheFolderHasBeenFollowed()
        {
            using var show = new PodcastPassHarness(entries: 3, firstDate: _day1);
            show.Hold(1);
            show.Hold(2);

            await show.PassAsync();
            var status = await show.Fetcher.StatusAsync(show.Podcast, TestContext.Current.CancellationToken);

            Assert.Equal(_day1.AddDays(2), status.FollowedTo);
            Assert.Equal(new[] { "g3" }, show.Host.Downloads);
            Assert.Equal(3, show.Episodes.Count);
        }
    }
}

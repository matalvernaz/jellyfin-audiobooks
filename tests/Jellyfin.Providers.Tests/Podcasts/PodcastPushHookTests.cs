using System;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Model.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The fetcher's half of new-episode notifications, through whole passes over a real folder: what a pass announces,
    /// once, and what it never does (back catalogue, asked for, older than two weeks, failed, nothing new), and that a broken
    /// sender never breaks the pass.
    /// </summary>
    public class PodcastPushHookTests
    {
        private static DateTime Recently => DateTime.UtcNow.Date.AddDays(-7);

        [Fact]
        public async Task APassAnnouncesWhatItBroughtOnceWithTheNewestToOpen()
        {
            using var show = new PodcastPassHarness(entries: 6, firstDate: Recently);
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();

            var (podcastId, episodes) = Assert.Single(show.Push.Announced);
            Assert.Equal(show.Podcast.Id, podcastId);
            Assert.Equal(new[] { "Episode 6", "Episode 5" }, episodes.Select(episode => episode.Name));
            var newest = show.Episodes.Single(episode => episode.Name == "Episode 6");
            Assert.Equal(newest.Id, MediaBrowser.Providers.Podcasts.PodcastPushPlan.Newest(episodes).ItemId);
        }

        [Fact]
        public async Task ThePassAfterAnnouncesNothingAgain()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: Recently);
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();
            show.Delete(5);
            await show.PassAsync();

            Assert.Single(show.Push.Announced);
        }

        [Fact]
        public async Task ABackCatalogueIsNeverAnnounced()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: Recently, subscribedAt: DateTime.UtcNow);
            show.Order.Backfill = "latest:3";

            await show.PassAsync();

            Assert.Equal(3, show.Host.Downloads.Count);
            Assert.Empty(show.Push.Announced);
        }

        /// <summary>
        /// A new episode one listener asked for before the pass found it is announced all the same: everyone else with
        /// the show's notifications on is waiting for it as much (review 2026-10-29: the first reason recorded for it,
        /// "asked for", had hidden that it was new).
        /// </summary>
        [Fact]
        public async Task ANewEpisodeSomebodyAskedForIsAnnouncedAllTheSame()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: Recently);
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            show.Order.Wanted = new[] { new PodcastWantedEntry { Id = "g5" } };
            await show.PassAsync();

            Assert.Equal(new[] { "g5" }, show.Host.Downloads);
            var (_, episodes) = Assert.Single(show.Push.Announced);
            Assert.Single(episodes);
        }

        /// <summary>
        /// Apple being slow does not hold the pass, and with it the show's lock (a listener's Get, the owner's Remove):
        /// the sending is started and not waited for (review 2026-10-29).
        /// </summary>
        [Fact]
        public async Task ASlowSenderDoesNotHoldThePass()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: Recently);
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            var release = new TaskCompletionSource();
            show.Push.Slow = release.Task;
            var pass = show.PassAsync();
            var first = await Task.WhenAny(pass, Task.Delay(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
            release.SetResult();

            Assert.Same(pass, first);
            Assert.Single(show.Push.Announced);
        }

        /// <summary>An episode older than the newest held, fetched because somebody asked for it, is not announced.</summary>
        [Fact]
        public async Task AnOldEpisodeSomebodyAskedForIsNotAnnounced()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: Recently);
            for (var n = 2; n <= 5; n++)
            {
                show.Hold(n);
            }

            show.Order.Wanted = new[] { new PodcastWantedEntry { Id = "g1" } };
            await show.PassAsync();

            Assert.Equal(new[] { "g1" }, show.Host.Downloads);
            Assert.Empty(show.Push.Announced);
        }

        [Fact]
        public async Task OnlyEpisodesFromTheLastTwoWeeksAreAnnounced()
        {
            // Episodes a day apart, the fifth 14.5 days old and the sixth 13.5.
            using var show = new PodcastPassHarness(entries: 6, firstDate: DateTime.UtcNow.AddDays(-18.5));
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();

            Assert.Equal(new[] { "g5", "g6" }, show.Host.Downloads);
            var (_, episodes) = Assert.Single(show.Push.Announced);
            Assert.Equal(new[] { "Episode 6" }, episodes.Select(episode => episode.Name));
        }

        [Fact]
        public async Task AnEpisodeThatFailedToDownloadIsNotAnnounced()
        {
            using var show = new PodcastPassHarness(entries: 6, firstDate: Recently);
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            show.Host.Missing["g6"] = true;
            await show.PassAsync();

            var (_, episodes) = Assert.Single(show.Push.Announced);
            Assert.Equal(new[] { "Episode 5" }, episodes.Select(episode => episode.Name));
        }

        [Fact]
        public async Task APassWithNothingNewAnnouncesNothing()
        {
            using var show = new PodcastPassHarness(entries: 3, firstDate: Recently);
            for (var n = 1; n <= 3; n++)
            {
                show.Hold(n);
            }

            await show.PassAsync();

            Assert.Empty(show.Host.Downloads);
            Assert.Empty(show.Push.Announced);
        }

        [Fact]
        public async Task ABrokenSenderNeverBreaksThePass()
        {
            using var show = new PodcastPassHarness(entries: 5, firstDate: Recently);
            for (var n = 1; n <= 4; n++)
            {
                show.Hold(n);
            }

            show.Push.Throws = true;
            await show.PassAsync();

            Assert.Single(show.Push.Announced);
            Assert.Contains("Episode 5", show.Files);
            Assert.Null(show.Order.LastError);
            Assert.Equal(show.Entries[4].PublishedAt, show.Order.FollowedTo);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The three fetch fixes of the 2026-10-09 audit (an episode deleted stays gone, the newest few counted over what
    /// rules keep out, what is new ahead of a back catalogue) where they meet a show somebody added: its order is
    /// followed from the moment of the add, starts with the latest episode or a serial's first, and is sorted into
    /// folders by routes that keep trailers and announcements out.
    /// </summary>
    public class PodcastFetchFixesTogetherTests
    {
        private const string Show = "/media/podcasts/Show";

        private static readonly DateTime _day1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime _added = _day1.AddDays(200);

        /// <summary>A feed of episodes 1 to <paramref name="count"/>, one a day from day 1, all out before the show was added.</summary>
        private static List<PodcastFeedEpisode> Feed(int count)
        {
            return Enumerable.Range(1, count)
                .Select(n => new PodcastFeedEpisode
                {
                    Title = "Episode " + n,
                    Guid = "g" + n,
                    EnclosureUrl = "https://example.invalid/" + n + ".mp3",
                    PublishedAt = _day1.AddDays(n),
                    EpisodeNumber = n,
                })
                .ToList();
        }

        private static PodcastLocalFile Held(int n) => new("Episode " + n, "Episode " + n, "g" + n);

        private static IEnumerable<string> Guids(PodcastFetchDecision decision) => decision.Entries.Select(entry => entry.Guid);

        private static IEnumerable<DateTime?> Dates(PodcastFetchDecision decision) => decision.Entries.Select(entry => entry.PublishedAt);

        /// <summary>
        /// A serial added starts with its first episode, and the pass that fetches it records the folder as followed
        /// to that episode's date, months before the add: the moment of the add still decides what is new.
        /// </summary>
        [Fact]
        public void ASerialStartedWithItsFirstEpisodeTakesNothingOldAsNewOnceHowFarItWasFollowedIsRecorded()
        {
            var feed = Feed(100);

            var first = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.FirstDownload(serial: true), _added, true, 100, followFrom: _added);
            var followedTo = PodcastFetchPlan.Advance(null, first.NewestHeld, Dates(first), _added);
            var next = PodcastFetchPlan.Decide(feed, new[] { Held(1) }, "Show", PodcastBackfill.None, _added, true, 100, followFrom: _added, followedTo: followedTo);

            Assert.Equal(new[] { "g1" }, Guids(first));
            Assert.Equal(_day1.AddDays(1), followedTo);
            Assert.Empty(next.Entries);
        }

        /// <summary>
        /// A show added starts with its latest episode; the next to come out arrives, somebody deletes it, and the
        /// moment of the add is older than it: how far the folder was followed keeps it from coming back.
        /// </summary>
        [Fact]
        public void AShowSomebodyAddedDoesNotFetchAgainTheNewestEpisodeDeletedFromIt()
        {
            var feed = Feed(5);
            var first = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.FirstDownload(serial: false), _added, true, 100, followFrom: _added);
            var followedTo = PodcastFetchPlan.Advance(null, first.NewestHeld, Dates(first), _added);

            feed.Add(new PodcastFeedEpisode { Title = "Episode 6", Guid = "g6", EnclosureUrl = "https://example.invalid/6.mp3", PublishedAt = _added.AddDays(1), EpisodeNumber = 6 });
            var second = PodcastFetchPlan.Decide(feed, new[] { Held(5) }, "Show", PodcastBackfill.None, _added, true, 100, followFrom: _added, followedTo: followedTo);
            followedTo = PodcastFetchPlan.Advance(followedTo, second.NewestHeld, Dates(second), _added.AddDays(2));

            var afterTheDelete = PodcastFetchPlan.Decide(feed, new[] { Held(5) }, "Show", PodcastBackfill.None, _added, true, 100, followFrom: _added, followedTo: followedTo);

            Assert.Equal(new[] { "g5" }, Guids(first));
            Assert.Equal(new[] { "g6" }, Guids(second));
            Assert.Empty(afterTheDelete.Entries);
        }

        /// <summary>
        /// A serial's first few come in the order they are heard, whatever the routes: an interrupted pass leaves the
        /// listener the beginning, not the third episode alone.
        /// </summary>
        [Fact]
        public void TheFirstEpisodesOfASerialComeInTheOrderTheyAreHeard()
        {
            var decision = PodcastFetchPlan.Decide(Feed(10), Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("first:3"), _added, true, 100, followFrom: _added);

            Assert.Equal(new[] { "g1", "g2", "g3" }, Guids(decision));
        }

        /// <summary>
        /// A show added is sorted by routes that keep trailers out, and its newest entry is a trailer: its latest
        /// episode is the newest one the routes let in, not nothing.
        /// </summary>
        [Fact]
        public void AnAddedShowsLatestEpisodeIsTheNewestTheRoutesLetIn()
        {
            var feed = Feed(5);
            feed.Add(new PodcastFeedEpisode { Title = "Season two is coming", Guid = "t1", EnclosureUrl = "https://example.invalid/t1.mp3", PublishedAt = _day1.AddDays(6), EpisodeType = "trailer" });
            var routes = PodcastOrganizer.Plan(feed, "Show").Routes;
            var sources = PodcastSources.Merge(new[] { (new PodcastFeedSource { Url = "https://feeds.example.invalid/own" }, (PodcastFeed?)new PodcastFeed { Title = "Show", Episodes = feed }) }, "Show");

            var plan = PodcastFetchPlanner.Plan(sources, Array.Empty<PodcastLocalFile>(), "Show", Show, PodcastBackfill.FirstDownload(serial: false), _added, true, 100, 0, null, null, Array.Empty<PodcastWantedEntry>(), routes, _ => Array.Empty<string>(), followFrom: _added);

            Assert.Equal(new[] { "g5" }, Guids(plan.Decision));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A podcast that keeps only its newest few, and an episode somebody asked for
    /// by name (2026-10-09): the ask wins, and "the newest N" are counted over the
    /// entries no rule keeps out, the way the keeping counts them.
    /// </summary>
    public class PodcastFetchPlanKeepTests
    {
        private static readonly DateTime _day1 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        private static List<PodcastFeedEpisode> Feed(int count)
        {
            return Enumerable.Range(1, count)
                .Select(n => new PodcastFeedEpisode
                {
                    Title = "Episode " + n,
                    Guid = "g" + n,
                    EnclosureUrl = "https://example.invalid/" + n + ".mp3",
                    PublishedAt = _day1.AddDays(n)
                })
                .ToList();
        }

        private static HashSet<string> Ids(params string[] ids) => new(ids, StringComparer.Ordinal);

        /// <summary>Before 2026-10-09 the keep filter dropped it, and the request sat in Wanted for ever.</summary>
        [Fact]
        public void AnOlderEpisodeAskedForIsFetchedWhateverKeepSays()
        {
            var feed = Feed(10);
            var local = new[] { new PodcastLocalFile("Episode 10", null, null) };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100, keep: 3, wanted: Ids("g2"));

            Assert.Equal(new[] { "g2" }, decision.Entries.Select(e => e.Guid));
            Assert.Equal(PodcastFetchPlan.WhyAskedFor, decision.Why[decision.Entries[0]]);
        }

        [Fact]
        public void AnAskDoesNotLetTheRestOfTheBackCatalogueIn()
        {
            var feed = Feed(10);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100, keep: 3, wanted: Ids("g2"));

            Assert.Equal(new[] { "g2", "g10", "g9", "g8" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>A trailer a rule keeps out is not one of the newest the podcast keeps, so it does not push an episode out of the count.</summary>
        [Fact]
        public void TheNewestKeptAreCountedOverTheEntriesNoRuleKeepsOut()
        {
            var feed = Feed(6);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100, keep: 2, excluded: Ids("g6"));

            Assert.Equal(new[] { "g5", "g4" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>
        /// "The newest 3" with a trailer among them (B11, podcast audit 2026-10-09): before,
        /// the newest three entries were taken and then the trailer dropped, so two came.
        /// </summary>
        [Fact]
        public void TheNewestFewAskedForAreCountedOverTheEntriesNoRuleKeepsOut()
        {
            var feed = Feed(6);
            feed[4].EpisodeType = "trailer";

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("latest:3"), null, false, 100, excluded: Ids("g5"));

            Assert.Equal(new[] { "g3", "g4", "g6" }, decision.Entries.Select(e => e.Guid).Order(StringComparer.Ordinal));
            Assert.All(decision.Entries, entry => Assert.Equal(PodcastFetchPlan.WhyBackCatalogue, decision.Why[entry]));
        }

        /// <summary>
        /// "The newest N" asked for and "keep the newest N" are one set: what the order brings,
        /// with what was already here, is exactly what the keeping keeps.
        /// </summary>
        [Fact]
        public void TheNewestFewAskedForAreTheNewestFewKept()
        {
            var feed = Feed(10);
            var excluded = Ids("g9", "g6");
            var local = new[] { new PodcastLocalFile("Episode 10", null, null) };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("latest:4"), null, false, 100, excluded: excluded);
            var kept = PodcastKeep.Newest(feed, 4, entry => excluded.Contains(entry.Guid));

            Assert.Equal(
                kept.Select(entry => entry.Guid).Order(StringComparer.Ordinal),
                decision.Entries.Concat(decision.Held.Where(kept.Contains)).Select(entry => entry.Guid).Order(StringComparer.Ordinal));
            Assert.Equal(new[] { "g10", "g5", "g7", "g8" }, kept.Select(entry => entry.Guid).Order(StringComparer.Ordinal));
        }

        /// <summary>An entry given up on after repeated failures still counts as one of the newest N: the order does not reach past it for an older one.</summary>
        [Fact]
        public void AnEntryGivenUpOnIsNotReplacedByAnOlderOne()
        {
            var feed = Feed(6);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("latest:3"), null, false, 100, skip: Ids("g6"));

            Assert.Equal(new[] { "g4", "g5" }, decision.Entries.Select(e => e.Guid).Order(StringComparer.Ordinal));
        }

        [Fact]
        public void AnAskedForEntryARuleKeepsOutIsFetchedAllTheSame()
        {
            var feed = Feed(6);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, null, false, 100, keep: 2, wanted: Ids("g6"), excluded: Ids("g6"));

            Assert.Equal(new[] { "g6" }, decision.Entries.Select(e => e.Guid));
        }
    }
}

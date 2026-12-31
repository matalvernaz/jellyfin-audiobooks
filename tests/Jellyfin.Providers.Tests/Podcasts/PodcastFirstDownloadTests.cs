using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What a show somebody adds starts with, as podcast players do it: its latest episode, or a serial story's first,
    /// and from then on only what comes out after it was added, with anything else a listener asks for.
    /// </summary>
    public class PodcastFirstDownloadTests
    {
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

        private static PodcastFetchDecision Pass(IReadOnlyList<PodcastFeedEpisode> feed, IReadOnlyCollection<PodcastLocalFile> held, PodcastBackfill order, DateTime? followFrom, IReadOnlySet<string>? wanted = null)
        {
            return PodcastFetchPlan.Decide(feed, held, "Show", order, _added, true, 100, wanted: wanted, followFrom: followFrom);
        }

        [Fact]
        public void ASerialShowStartsWithItsFirstEpisodeAndTheRestOfTheBackCatalogueStaysUnasked()
        {
            var feed = Feed(100);

            var first = Pass(feed, Array.Empty<PodcastLocalFile>(), PodcastBackfill.FirstDownload(serial: true), _added);
            Assert.Equal(new[] { "g1" }, first.Entries.Select(e => e.Guid));

            // The first pass finished its back catalogue order, so the next passes follow only.
            var second = Pass(feed, new[] { Held(1) }, PodcastBackfill.None, _added);
            Assert.Empty(second.Entries);

            feed.Add(new PodcastFeedEpisode { Title = "Episode 101", Guid = "g101", EnclosureUrl = "https://example.invalid/101.mp3", PublishedAt = _added.AddDays(1), EpisodeNumber = 101 });
            var third = Pass(feed, new[] { Held(1) }, PodcastBackfill.None, _added);
            Assert.Equal(new[] { "g101" }, third.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void WithoutAFloorAnOldOrderCatchesUpAsItAlwaysHas()
        {
            // An order made before shows had a floor: holding episode 1 makes everything after it new, as before.
            var caughtUp = Pass(Feed(100), new[] { Held(1) }, PodcastBackfill.None, followFrom: null);

            Assert.Equal(99, caughtUp.Entries.Count);
            Assert.Equal("g2", caughtUp.Entries[0].Guid);
        }

        [Fact]
        public void EpisodesAskedForFromTheBackCatalogueComeAloneAndTheRestStayUnasked()
        {
            var feed = Feed(100);
            var wanted = new HashSet<string>(new[] { "g2", "g3", "g4", "g5" }, StringComparer.Ordinal);

            var asked = Pass(feed, new[] { Held(1) }, PodcastBackfill.None, _added, wanted);
            Assert.Equal(new[] { "g2", "g3", "g4", "g5" }, asked.Entries.Select(e => e.Guid));

            var after = Pass(feed, Enumerable.Range(1, 5).Select(Held).ToList(), PodcastBackfill.None, _added);
            Assert.Empty(after.Entries);
        }

        [Fact]
        public void AnEpisodicShowStartsWithItsLatestEpisode()
        {
            var first = Pass(Feed(30), Array.Empty<PodcastLocalFile>(), PodcastBackfill.FirstDownload(serial: false), _added);

            Assert.Equal(new[] { "g30" }, first.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void TheFirstEpisodeIsNotATrailerOrABonusPostedBeforeIt()
        {
            var feed = Feed(5);
            feed.Insert(0, new PodcastFeedEpisode { Title = "Trailer", Guid = "t", EnclosureUrl = "https://example.invalid/t.mp3", PublishedAt = _day1.AddDays(-2), EpisodeType = "trailer" });
            feed.Insert(1, new PodcastFeedEpisode { Title = "Meet the cast", Guid = "b", EnclosureUrl = "https://example.invalid/b.mp3", PublishedAt = _day1.AddDays(-1), EpisodeType = "bonus" });

            var first = Pass(feed, Array.Empty<PodcastLocalFile>(), PodcastBackfill.Parse("first:1"), _added);

            Assert.Equal(new[] { "g1" }, first.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void FirstGoesByDateThenSeasonAndEpisodeNumberWithUndatedEpisodesLast()
        {
            var feed = new List<PodcastFeedEpisode>
            {
                new() { Title = "Undated", Guid = "u", EnclosureUrl = "https://example.invalid/u.mp3", EpisodeNumber = 0 },
                new() { Title = "Two", Guid = "two", EnclosureUrl = "https://example.invalid/2.mp3", PublishedAt = _day1, EpisodeNumber = 2 },
                new() { Title = "One", Guid = "one", EnclosureUrl = "https://example.invalid/1.mp3", PublishedAt = _day1, EpisodeNumber = 1 },
            };

            var first = Pass(feed, Array.Empty<PodcastLocalFile>(), PodcastBackfill.Parse("first:1"), _added);
            var firstTwo = Pass(feed, Array.Empty<PodcastLocalFile>(), PodcastBackfill.Parse("first:2"), _added);

            Assert.Equal(new[] { "one" }, first.Entries.Select(e => e.Guid));
            Assert.Equal(new[] { "one", "two" }, firstTwo.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void AnOrderWithNoBeginningStillLeavesAHandMadeFolderUnfilled()
        {
            // An order the library made for a folder it identified: no beginning, no floor, and files that match
            // nothing in the feed. Nothing counts as new, as before.
            var feed = Feed(10);
            var unmatched = new[] { new PodcastLocalFile("my own name for it", null, null) };

            var decision = PodcastFetchPlan.Decide(feed, unmatched, "Show", PodcastBackfill.None, null, true, 100);

            Assert.Empty(decision.Entries);
            Assert.Equal("No file here matches the feed, so nothing counts as new; a hand-made folder is not filled unasked.", decision.Reason);
        }

        [Theory]
        [InlineData("first", "first:1")]
        [InlineData("first:3", "first:3")]
        [InlineData("FIRST:2", "first:2")]
        [InlineData("first:600", "all")]
        public void FirstIsReadAndWrittenLikeLatest(string text, string stored)
        {
            Assert.Equal(stored, PodcastBackfill.Parse(text).ToString());
        }

        [Theory]
        [InlineData("first:0")]
        [InlineData("first:-1")]
        [InlineData("first:x")]
        public void AFirstWithoutAPositiveCountIsNotAChoice(string text)
        {
            Assert.False(PodcastBackfill.TryParse(text, out _));
        }

        [Fact]
        public void TheFirstDownloadIsTheLatestEpisodeOrASerialShowsFirst()
        {
            Assert.Equal("latest:1", PodcastBackfill.FirstDownload(serial: false).ToString());
            Assert.Equal("first:1", PodcastBackfill.FirstDownload(serial: true).ToString());
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Deleting the newest episode of a followed podcast (B2, podcast audit 2026-10-09).
    /// "New" meant newer than the newest entry held, and nothing remembered a deletion, so
    /// the deleted episode was new again at the next pass and came back. Each pass now
    /// records how far the folder has been followed, and that never goes back: whatever is
    /// deleted, by the app, over the network share or by hand, stays gone unless somebody
    /// asks for it or orders the back catalogue.
    /// </summary>
    public class PodcastFollowedToTests
    {
        private static readonly DateTime _day1 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        private static readonly DateTime _now = _day1.AddDays(60);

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

        private static PodcastLocalFile[] Held(params int[] numbers) => numbers.Select(n => new PodcastLocalFile("Episode " + n, null, null)).ToArray();

        private static IEnumerable<string> Guids(PodcastFetchDecision decision) => decision.Entries.Select(entry => entry.Guid);

        /// <summary>The pass that saw episodes 1 to 6 records how far the folder had been followed.</summary>
        private static DateTime? AfterAPassThatHeld(IReadOnlyList<PodcastFeedEpisode> feed, params int[] held)
        {
            var pass = PodcastFetchPlan.Decide(feed, Held(held), "Show", PodcastBackfill.None, _day1, true, 100);
            return PodcastFetchPlan.Advance(null, pass.NewestHeld, null, _now);
        }

        [Fact]
        public void TheNewestEpisodeDeletedIsNotFetchedAgain()
        {
            var feed = Feed(6);
            var followedTo = AfterAPassThatHeld(feed, 1, 2, 3, 4, 5, 6);

            var decision = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4, 5), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Equal(_day1.AddDays(6), followedTo);
            Assert.Empty(decision.Entries);
        }

        [Fact]
        public void EveryEpisodeDeletedBringsNothingBack()
        {
            var feed = Feed(6);
            var followedTo = AfterAPassThatHeld(feed, 1, 2, 3, 4, 5, 6);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Empty(decision.Entries);
        }

        /// <summary>An older episode deleted once sits below a newer one; deleting the newer one later must not bring the older back either.</summary>
        [Fact]
        public void DeletionsAddUp()
        {
            var feed = Feed(6);
            var followedTo = AfterAPassThatHeld(feed, 1, 2, 3, 4, 6);

            var decision = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Empty(decision.Entries);
        }

        [Fact]
        public void WhatComesOutAfterwardsStillComes()
        {
            var feed = Feed(8);
            var followedTo = AfterAPassThatHeld(Feed(6), 1, 2, 3, 4, 5, 6);

            var decision = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4, 5), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Equal(new[] { "g7", "g8" }, Guids(decision));
            Assert.All(decision.Entries, entry => Assert.Equal(PodcastFetchPlan.WhyNew, decision.Why[entry]));
        }

        [Fact]
        public void AnEpisodeDeletedComesBackWhenSomebodyAsksForIt()
        {
            var feed = Feed(6);
            var followedTo = AfterAPassThatHeld(feed, 1, 2, 3, 4, 5, 6);

            var asked = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4, 5), "Show", PodcastBackfill.None, _day1, true, 100, wanted: new HashSet<string> { "g6" }, followedTo: followedTo);
            var ordered = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4, 5), "Show", PodcastBackfill.Parse("latest:1"), _day1, true, 100, followedTo: followedTo);

            Assert.Equal(new[] { "g6" }, Guids(asked));
            Assert.Equal(PodcastFetchPlan.WhyAskedFor, asked.Why[asked.Entries[0]]);
            Assert.Equal(new[] { "g6" }, Guids(ordered));
            Assert.Equal(PodcastFetchPlan.WhyBackCatalogue, ordered.Why[ordered.Entries[0]]);
        }

        /// <summary>The 09-30 rule still holds: what is held decides, never the order's date, so a pause and a resume hide nothing.</summary>
        [Fact]
        public void AnOrderPlacedLaterStillHidesNothing()
        {
            var feed = Feed(6);
            var followedTo = AfterAPassThatHeld(feed, 1, 2, 3);

            var decision = PodcastFetchPlan.Decide(feed, Held(1, 2, 3), "Show", PodcastBackfill.None, _day1.AddDays(100), true, 100, followedTo: followedTo);

            Assert.Equal(new[] { "g4", "g5", "g6" }, Guids(decision));
        }

        /// <summary>With nothing held, an order placed after the folder was last followed starts from the order.</summary>
        [Fact]
        public void AnEmptiedFolderOrderedAgainStartsFromTheLaterOfTheTwo()
        {
            var feed = Feed(6);

            var orderedLater = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, _day1.AddDays(4.5), true, 100, followedTo: _day1.AddDays(3));
            var orderedEarlier = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, _day1.AddDays(2.5), true, 100, followedTo: _day1.AddDays(5));

            Assert.Equal(new[] { "g5", "g6" }, Guids(orderedLater));
            Assert.Equal(new[] { "g6" }, Guids(orderedEarlier));
        }

        /// <summary>Only exact holds say how far the feed was followed: a loose match or an administrator's word says what a file is.</summary>
        [Fact]
        public void OnlyAnExactHoldCountsAsHowFarTheFolderWasFollowed()
        {
            var feed = Feed(6);
            feed[5].Title = "Episode 6 A Very Special Finale";
            var local = new[] { new PodcastLocalFile("Episode 2", null, null), new PodcastLocalFile("Bonus - Episode 6 A Very Special Finale Extended", null, null) };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100);

            Assert.Equal(_day1.AddDays(2), decision.NewestHeld);
            Assert.Contains(decision.Held, entry => entry.Guid == "g6");
        }

        /// <summary>The preview's sentence says why nothing comes: a deleted episode is not a gap.</summary>
        [Fact]
        public void TheReasonSaysADeletedEpisodeIsNotFetchedAgain()
        {
            var feed = Feed(6);
            var followedTo = AfterAPassThatHeld(feed, 1, 2, 3, 4, 5, 6);

            var newestDeleted = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4, 5), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);
            var allDeleted = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);
            var noneDeleted = PodcastFetchPlan.Decide(feed, Held(2, 3, 4, 5, 6), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Equal("Nothing new since the newest episode this folder has had; one deleted since is not fetched again unasked.", newestDeleted.Reason);
            Assert.Equal(newestDeleted.Reason, allDeleted.Reason);
            Assert.Equal("Nothing new since the newest episode held.", noneDeleted.Reason);
        }

        [Fact]
        public void HowFarTheFolderHasBeenFollowedNeverGoesBack()
        {
            Assert.Equal(_day1.AddDays(6), PodcastFetchPlan.Advance(_day1.AddDays(6), _day1.AddDays(4), null, _now));
            Assert.Equal(_day1.AddDays(6), PodcastFetchPlan.Advance(_day1.AddDays(6), null, null, _now));
            Assert.Equal(_day1.AddDays(7), PodcastFetchPlan.Advance(_day1.AddDays(6), _day1.AddDays(7), null, _now));
            Assert.Null(PodcastFetchPlan.Advance(null, null, Array.Empty<DateTime?>(), _now));
        }

        /// <summary>What a pass fetched is held from then on: deleted before the next pass, it stays gone too.</summary>
        [Fact]
        public void WhatAPassFetchedCountsAsFollowed()
        {
            var followedTo = PodcastFetchPlan.Advance(_day1.AddDays(4), _day1.AddDays(4), new DateTime?[] { _day1.AddDays(5), null, _day1.AddDays(7), _day1.AddDays(6) }, _now);

            var decision = PodcastFetchPlan.Decide(Feed(7), Held(1, 2, 3, 4), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Equal(_day1.AddDays(7), followedTo);
            Assert.Empty(decision.Entries);
        }

        /// <summary>
        /// A date in the future (a feed's typo) counts only as far as the pass that saw it, or
        /// every episode released before it would never come. The price: such an entry, deleted,
        /// is new again until its date has passed.
        /// </summary>
        [Fact]
        public void AFutureDateCountsOnlyAsFarAsThePassThatSawIt()
        {
            var feed = Feed(3);
            feed.Add(new PodcastFeedEpisode { Title = "Typo", Guid = "typo", EnclosureUrl = "https://example.invalid/typo.mp3", PublishedAt = _now.AddYears(1) });
            feed.Add(new PodcastFeedEpisode { Title = "Out Tomorrow", Guid = "next", EnclosureUrl = "https://example.invalid/next.mp3", PublishedAt = _now.AddDays(1) });

            var followedTo = PodcastFetchPlan.Advance(null, _now.AddYears(1), null, _now);

            // The typo was deleted; what came out after the pass that saw it is new.
            var decision = PodcastFetchPlan.Decide(feed, Held(1, 2, 3), "Show", PodcastBackfill.None, _day1, true, 100, followedTo: followedTo);

            Assert.Equal(_now, followedTo);
            Assert.Equal(new[] { "next", "typo" }, Guids(decision));
        }
    }
}

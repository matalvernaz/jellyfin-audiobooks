using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Which entries a pass fetches, for every kind of order and folder.
    /// </summary>
    public class PodcastFetchPlanTests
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

        private static PodcastLocalFile File(string stem, string? entryId = null)
        {
            return new PodcastLocalFile(stem, null, entryId);
        }

        [Fact]
        public void AllFetchesWhatIsMissingNewestFirst()
        {
            var feed = Feed(5);
            var local = new[] { File("Episode 2"), File("Episode 4") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("all"), null, false, 100);

            Assert.Equal(2, decision.Present);
            Assert.Equal(new[] { "g5", "g3", "g1" }, decision.Entries.Select(e => e.Guid));
            Assert.Equal(string.Empty, decision.Reason);
        }

        [Fact]
        public void LatestFetchesTheNewestFewNotHeld()
        {
            var feed = Feed(10);
            var local = new[] { File("Episode 10") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("latest:3"), null, false, 100);

            Assert.Equal(new[] { "g9", "g8" }, decision.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void FollowingFetchesOnlyWhatIsNewerThanTheNewestHeld()
        {
            var feed = Feed(6);
            var local = new[] { File("Episode 1"), File("Episode 3") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100);

            Assert.Equal(new[] { "g4", "g5", "g6" }, decision.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void TheOrderDateBoundsWhatIsNewInAnEmptyFolder()
        {
            var feed = Feed(6);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, _day1.AddDays(4), true, 100);

            Assert.Equal(new[] { "g5", "g6" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>Pausing and resuming stamps a new order date; the gap since the newest held episode must still be fetched.</summary>
        [Fact]
        public void AnOrderPlacedLaterDoesNotHideTheGapSinceTheNewestHeld()
        {
            var feed = Feed(6);
            var local = new[] { File("Episode 3") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, _day1.AddDays(100), true, 100);

            Assert.Equal(new[] { "g4", "g5", "g6" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>The same episode under a longer local name, and the same length, is not fetched a second time.</summary>
        [Fact]
        public void AnEpisodeHeldUnderALongerNameIsNotFetchedAgain()
        {
            var older = new PodcastFeedEpisode { Title = "Dew or Dew Not", Guid = "o", EnclosureUrl = "https://example.invalid/o.mp3", PublishedAt = _day1 };
            var mossborn = new PodcastFeedEpisode { Title = "The Mossborn Identity", Guid = "m", EnclosureUrl = "https://example.invalid/m.mp3", PublishedAt = _day1.AddDays(14), Duration = TimeSpan.FromSeconds(4182) };
            var after = new PodcastFeedEpisode { Title = "Strutting the Stuff", Guid = "s", EnclosureUrl = "https://example.invalid/s.mp3", PublishedAt = _day1.AddDays(28) };
            var local = new[]
            {
                File("Dew or Dew Not"),
                new PodcastLocalFile("23 - D&D Actual Play - The Mossborn Identity", "D&D Actual Play: The Mossborn Identity", null, TimeSpan.FromSeconds(4182)),
            };

            var decision = PodcastFetchPlan.Decide(new[] { older, mossborn, after }, local, "Mission to Zyxx", PodcastBackfill.None, null, true, 100);

            Assert.Equal(new[] { "s" }, decision.Entries.Select(e => e.Guid));
            Assert.Equal(2, decision.Present);
        }

        /// <summary>A name that fits loosely but a length that does not is a different recording, and the episode is fetched.</summary>
        [Fact]
        public void ALengthThatDisagreesVetoesTheLooseMatch()
        {
            var partTwo = new PodcastFeedEpisode { Title = "The Long Night Part Two", Guid = "2", EnclosureUrl = "https://example.invalid/2.mp3", PublishedAt = _day1, Duration = TimeSpan.FromMinutes(33) };
            var preview = new[] { new PodcastLocalFile("The Long Night Part Two Preview", null, null, TimeSpan.FromMinutes(3)) };
            var sameLength = new[] { new PodcastLocalFile("The Long Night Part Two Preview", null, null, TimeSpan.FromSeconds((33 * 60) + 12)) };

            var vetoed = PodcastFetchPlan.Decide(new[] { partTwo }, preview, "Show", PodcastBackfill.Parse("all"), null, false, 100);
            var held = PodcastFetchPlan.Decide(new[] { partTwo }, sameLength, "Show", PodcastBackfill.Parse("all"), null, false, 100);

            Assert.Equal(new[] { "2" }, vetoed.Entries.Select(e => e.Guid));
            Assert.Empty(held.Entries);
        }

        /// <summary>A loose match that is wrong must not hide the entries after it: only exact holds set the cut-off.</summary>
        [Fact]
        public void ALooseHoldNeverMovesTheCutOff()
        {
            var feed = Feed(6);
            feed[5].Title = "Episode 6 A Very Special Finale";
            var local = new[] { File("Episode 2"), File("Bonus - Episode 6 A Very Special Finale Extended") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100);

            Assert.Equal(new[] { "g3", "g4", "g5" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>Two entries that both fit loosely are nobody's match.</summary>
        [Fact]
        public void TwoLooseFitsAreNoMatch()
        {
            var a = new PodcastFeedEpisode { Title = "Omega Station", Guid = "a", EnclosureUrl = "https://example.invalid/a.mp3", PublishedAt = _day1 };
            var b = new PodcastFeedEpisode { Title = "Omega Station Live", Guid = "b", EnclosureUrl = "https://example.invalid/b.mp3", PublishedAt = _day1.AddDays(1) };
            var local = new[] { File("Omega Station Live Extended Edition") };

            var decision = PodcastFetchPlan.Decide(new[] { a, b }, local, "Show", PodcastBackfill.Parse("all"), null, false, 100);

            Assert.Equal(new[] { "b", "a" }, decision.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void AHandMadeFolderThatMatchesNothingIsNotFilled()
        {
            var feed = Feed(6);
            var local = new[] { File("Something Else Entirely"), File("Another Unrelated File") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100);

            Assert.Empty(decision.Entries);
            Assert.Contains("hand-made", decision.Reason, StringComparison.Ordinal);
        }

        [Fact]
        public void AnEmptyFolderWithNoOrderDateGetsNothing()
        {
            var decision = PodcastFetchPlan.Decide(Feed(3), Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, null, true, 100);

            Assert.Empty(decision.Entries);
            Assert.NotEqual(string.Empty, decision.Reason);
        }

        [Fact]
        public void NotFollowedAndNoOrderMeansNothing()
        {
            var decision = PodcastFetchPlan.Decide(Feed(3), Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.None, _day1, false, 100);

            Assert.Empty(decision.Entries);
            Assert.Equal("This podcast is not followed.", decision.Reason);
        }

        [Fact]
        public void TheLibrarysOwnMatchCountsEvenWhenTheNameDoesNot()
        {
            var feed = Feed(3);
            var local = new[] { File("renamed by hand", "g3") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100);

            Assert.Equal(1, decision.Present);
            Assert.Empty(decision.Entries);
            Assert.Equal("Nothing new since the newest episode held.", decision.Reason);
        }

        [Fact]
        public void AnEntryWithoutAudioIsNeverFetched()
        {
            var feed = Feed(2);
            feed[1].EnclosureUrl = null;

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100);

            Assert.Equal(new[] { "g1" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>A back catalogue longer than a pass begins with its newest and continues back from there at the next pass.</summary>
        [Fact]
        public void APassIsCappedAndContinuesBackFromTheNewest()
        {
            var feed = Feed(10);

            var first = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 4);
            var second = PodcastFetchPlan.Decide(feed, new[] { File("Episode 7"), File("Episode 8"), File("Episode 9"), File("Episode 10") }, "Show", PodcastBackfill.Parse("all"), null, false, 4);

            Assert.Equal(new[] { "g10", "g9", "g8", "g7" }, first.Entries.Select(e => e.Guid));
            Assert.Equal(new[] { "g6", "g5", "g4", "g3" }, second.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void ABackCatalogueOrderAndFollowingCombineWithoutRepeats()
        {
            var feed = Feed(6);
            var local = new[] { File("Episode 3") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("latest:2"), null, true, 100);

            Assert.Equal(new[] { "g4", "g5", "g6" }, decision.Entries.Select(e => e.Guid));
        }

        /// <summary>
        /// A podcast that keeps only its newest few is not filled with episodes
        /// that would be removed again at the end of the same pass.
        /// </summary>
        [Fact]
        public void KeepingOnlyTheNewestFewBoundsWhatIsFetched()
        {
            var feed = Feed(10);
            var local = new[] { File("Episode 9") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("all"), null, false, 100, keep: 3);

            Assert.Equal(new[] { "g10", "g8" }, decision.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void KeepingEverythingLeavesTheOrderAlone()
        {
            var feed = Feed(4);

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100, keep: 0);

            Assert.Equal(4, decision.Entries.Count);
        }

        /// <summary>A failure older than a later success sits below the date bound; the retry list brings it back.</summary>
        [Fact]
        public void AnEntryMissedEarlierIsFetchedAgainBelowTheNewestHeld()
        {
            var feed = Feed(3);
            var local = new[] { File("Episode 1"), File("Episode 3") };
            var retry = new HashSet<string>(StringComparer.Ordinal) { "g2" };

            var without = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100);
            var with = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100, retry: retry);

            Assert.Empty(without.Entries);
            Assert.Equal("Nothing new since the newest episode held.", without.Reason);
            Assert.Equal(new[] { "g2" }, with.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void AnEntryGivenUpOnIsLeftOutOfEveryOrder()
        {
            var feed = Feed(3);
            var skip = new HashSet<string>(StringComparer.Ordinal) { "g2" };

            var all = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100, skip: skip);
            var follow = PodcastFetchPlan.Decide(feed, new[] { File("Episode 1") }, "Show", PodcastBackfill.None, null, true, 100, skip: skip);
            var retried = PodcastFetchPlan.Decide(feed, new[] { File("Episode 1") }, "Show", PodcastBackfill.None, null, true, 100, retry: skip, skip: skip);

            Assert.Equal(new[] { "g3", "g1" }, all.Entries.Select(e => e.Guid));
            Assert.Equal(new[] { "g3" }, follow.Entries.Select(e => e.Guid));
            Assert.Equal(new[] { "g3" }, retried.Entries.Select(e => e.Guid));
        }

        /// <summary>
        /// Two entries with one title: two dated files hold both; a plain file beside
        /// a file the fetcher stamped holds the one left; a plain file alone holds neither.
        /// </summary>
        [Fact]
        public void EntriesSharingATitleAreToldApartByDateOrByWhatIsLeft()
        {
            var trailerOne = new PodcastFeedEpisode { Title = "Trailer", Guid = "t1", EnclosureUrl = "https://example.invalid/t1.mp3", PublishedAt = _day1 };
            var trailerTwo = new PodcastFeedEpisode { Title = "Trailer", Guid = "t2", EnclosureUrl = "https://example.invalid/t2.mp3", PublishedAt = _day1.AddDays(30) };
            var feed = new[] { trailerOne, trailerTwo };

            var dated = PodcastFetchPlan.Decide(feed, new[] { File("2026-09-01 - Trailer"), File("2026-10-01 - Trailer") }, "Show", PodcastBackfill.Parse("all"), null, true, 100);
            var stamped = PodcastFetchPlan.Decide(feed, new[] { File("Trailer"), File("Trailer (2026-10-01)", "t2") }, "Show", PodcastBackfill.Parse("all"), null, true, 100);
            var ambiguous = PodcastFetchPlan.Decide(feed, new[] { File("Trailer") }, "Show", PodcastBackfill.Parse("all"), null, true, 100);

            Assert.Equal(2, dated.Present);
            Assert.Empty(dated.Entries);
            Assert.Equal(2, stamped.Present);
            Assert.Empty(stamped.Entries);
            Assert.Equal(0, ambiguous.Present);
            Assert.Equal(new[] { "t2", "t1" }, ambiguous.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void EverythingHeldIsSaidSo()
        {
            var feed = Feed(2);
            var local = new[] { File("Episode 1"), File("Episode 2") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("all"), null, true, 100);

            Assert.Empty(decision.Entries);
            Assert.Equal("Every entry the feed lists is here.", decision.Reason);
        }

        /// <summary>A feed added later: only what it publishes from then on comes unasked.</summary>
        [Fact]
        public void AnAddedFeedBringsOnlyWhatComesOutAfterItWasAdded()
        {
            var feed = Feed(10);
            var added = _day1.AddDays(6).AddHours(12);
            var local = new[] { File("Episode 2") };

            // Episode 2 held sets the cut-off at day 3: everything after it is new, except what the feed published before it was added.
            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100, floor: _ => added);

            Assert.Equal(new[] { "g7", "g8", "g9", "g10" }, decision.Entries.Select(e => e.Guid));
            Assert.All(decision.Entries, entry => Assert.Equal(PodcastFetchPlan.WhyNew, decision.Why[entry]));
        }

        [Fact]
        public void TheBackCatalogueOrderLeavesAnAddedFeedsOlderEntries()
        {
            var feed = Feed(5);
            var added = _day1.AddDays(3).AddHours(12);

            var all = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100, floor: _ => added);
            var latest = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("latest:5"), null, false, 100, floor: _ => added);

            Assert.Equal(new[] { "g5", "g4" }, all.Entries.Select(e => e.Guid));
            Assert.Equal(new[] { "g5", "g4" }, latest.Entries.Select(e => e.Guid));
        }

        [Fact]
        public void AnEntryAskedForComesWhateverTheOrderSays()
        {
            var feed = Feed(5);
            var local = new[] { File("Episode 5") };
            var wanted = new HashSet<string> { "g2" };
            var skip = new HashSet<string> { "g2" };

            // Not followed, older than the newest held, before its feed was added, and given up on once: asked for, it comes.
            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, false, 100, skip: skip, floor: _ => _day1.AddDays(30), wanted: wanted);

            var entry = Assert.Single(decision.Entries);
            Assert.Equal("g2", entry.Guid);
            Assert.Equal(PodcastFetchPlan.WhyAskedFor, decision.Why[entry]);
        }

        [Fact]
        public void AnEntryAskedForThatIsHereIsNotFetchedAgain()
        {
            var feed = Feed(3);
            var local = new[] { File("Episode 2") };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, false, 100, wanted: new HashSet<string> { "g2" });

            Assert.Empty(decision.Entries);
            Assert.Contains(decision.Held, entry => entry.Guid == "g2");
        }

        [Fact]
        public void AnEntryKeptOutIsNotFetchedUnlessAskedFor()
        {
            var feed = Feed(4);
            var local = new[] { File("Episode 1") };
            var excluded = new HashSet<string> { "g3" };

            var unasked = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.Parse("all"), null, true, 100, excluded: excluded);
            var asked = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, false, 100, wanted: new HashSet<string> { "g3" }, excluded: excluded);

            Assert.Equal(new[] { "g2", "g4" }, unasked.Entries.Select(e => e.Guid));
            Assert.Equal("g3", Assert.Single(asked.Entries).Guid);
        }

        [Fact]
        public void EachEntrySaysWhyItIsFetched()
        {
            var feed = Feed(6);
            var local = new[] { File("Episode 4") };
            var retry = new HashSet<string> { "g1" };
            var wanted = new HashSet<string> { "g2" };

            var decision = PodcastFetchPlan.Decide(feed, local, "Show", PodcastBackfill.None, null, true, 100, retry: retry, wanted: wanted);

            // In the order the pass takes them: asked for, new, tried again.
            Assert.Equal(new[] { "g2", "g5", "g6", "g1" }, decision.Entries.Select(e => e.Guid));
            Assert.Equal(
                new[] { PodcastFetchPlan.WhyAskedFor, PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyTriedAgain },
                decision.Entries.Select(entry => decision.Why[entry]));
        }
    }
}

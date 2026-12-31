using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The order a pass takes what it fetches (B12, podcast audit 2026-10-09). Before, every
    /// chosen entry went oldest first and a pass took the first hundred, so "every episode"
    /// of 99% Invisible (832) would have taken nine passes, two days, with the newest episode
    /// last and any episode that came out meanwhile queued behind the rest. Now: what
    /// somebody asked for, then what is new, then what earlier passes could not get, then the
    /// back catalogue, newest first unless the podcast's routes number files as they arrive.
    /// </summary>
    public class PodcastFetchOrderTests
    {
        private const string Show = "/media/podcasts/Show";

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

        private static PodcastLocalFile[] Held(params int[] numbers) => numbers.Select(n => new PodcastLocalFile("Episode " + n, null, null)).ToArray();

        private static HashSet<string> Ids(params string[] ids) => new(ids, StringComparer.Ordinal);

        private static IEnumerable<string> Guids(PodcastFetchDecision decision) => decision.Entries.Select(entry => entry.Guid);

        /// <summary>An order for every episode, placed after episode 8 came out: 9 and 10 are new and come first, then the rest from the newest back.</summary>
        [Fact]
        public void WhatComesOutAfterTheOrderComesBeforeTheBackCatalogue()
        {
            var decision = PodcastFetchPlan.Decide(Feed(10), Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), _day1.AddDays(8.5), true, 4);

            Assert.Equal(new[] { "g9", "g10", "g8", "g7" }, Guids(decision));
            Assert.Equal(
                new[] { PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyBackCatalogue, PodcastFetchPlan.WhyBackCatalogue },
                decision.Entries.Select(entry => decision.Why[entry]));
        }

        [Fact]
        public void ABackCatalogueTakenOldestFirstComesOldestFirstPassAfterPass()
        {
            var first = PodcastFetchPlan.Decide(Feed(10), Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 4, oldestFirst: true);
            var second = PodcastFetchPlan.Decide(Feed(10), Held(1, 2, 3, 4), "Show", PodcastBackfill.Parse("all"), null, false, 4, oldestFirst: true);

            Assert.Equal(new[] { "g1", "g2", "g3", "g4" }, Guids(first));
            Assert.Equal(new[] { "g5", "g6", "g7", "g8" }, Guids(second));
        }

        /// <summary>
        /// Halfway through a back catalogue taken oldest first, everything after the newest held
        /// is newer than it; only what came out after the order is new, and it does not wait.
        /// </summary>
        [Fact]
        public void AnEpisodeOutSinceTheOrderDoesNotWaitBehindABackCatalogueTakenOldestFirst()
        {
            var feed = Feed(11);

            // Ordered after episode 10 came out; the first pass brought 1 to 4; episode 11 has come out since.
            var decision = PodcastFetchPlan.Decide(feed, Held(1, 2, 3, 4), "Show", PodcastBackfill.Parse("all"), _day1.AddDays(10.5), true, 3, oldestFirst: true);

            Assert.Equal(new[] { "g11", "g5", "g6" }, Guids(decision));
            Assert.Equal(PodcastFetchPlan.WhyNew, decision.Why[decision.Entries[0]]);
            Assert.Equal(PodcastFetchPlan.WhyBackCatalogue, decision.Why[decision.Entries[1]]);
        }

        /// <summary>Somebody waiting for an episode is not kept waiting by a back catalogue: before, "all" took the oldest hundred first, and an ask for a newer one waited six hours.</summary>
        [Fact]
        public void WhatSomebodyAskedForComesFirstWhateverTheCap()
        {
            var decision = PodcastFetchPlan.Decide(Feed(10), Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 3, wanted: Ids("g5"), oldestFirst: true);

            Assert.Equal(new[] { "g5", "g1", "g2" }, Guids(decision));
            Assert.Equal(PodcastFetchPlan.WhyAskedFor, decision.Why[decision.Entries[0]]);
        }

        [Fact]
        public void WhatEarlierPassesCouldNotGetComesAfterTheNewAndBeforeTheBackCatalogue()
        {
            var decision = PodcastFetchPlan.Decide(Feed(8), Held(4), "Show", PodcastBackfill.Parse("latest:6"), null, true, 100, retry: Ids("g2"));

            Assert.Equal(new[] { "g5", "g6", "g7", "g8", "g2", "g3" }, Guids(decision));
            Assert.Equal(
                new[] { PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyNew, PodcastFetchPlan.WhyTriedAgain, PodcastFetchPlan.WhyBackCatalogue },
                decision.Entries.Select(entry => decision.Why[entry]));
        }

        /// <summary>An entry with no date cannot be placed by its date: it comes after the dated ones of its kind.</summary>
        [Fact]
        public void AnUndatedEntryComesAfterTheDatedOnes()
        {
            var feed = Feed(4);
            feed.Add(new PodcastFeedEpisode { Title = "Undated", Guid = "u", EnclosureUrl = "https://example.invalid/u.mp3" });

            var decision = PodcastFetchPlan.Decide(feed, Array.Empty<PodcastLocalFile>(), "Show", PodcastBackfill.Parse("all"), null, false, 100);

            Assert.Equal(new[] { "g4", "g3", "g2", "g1", "u" }, Guids(decision));
        }

        [Fact]
        public void APlanWithoutNumberedRoutesTakesTheBackCatalogueNewestFirst()
        {
            var sources = PodcastSources.Merge(new[] { (new PodcastFeedSource { Url = "https://feeds.example.invalid/own" }, (PodcastFeed?)new PodcastFeed { Title = "Show", Episodes = Feed(6) }) }, "Show");
            var routes = new[] { new PodcastRoute { Type = "trailer", Skip = true }, new PodcastRoute { Folder = "Bonus", Name = "{episode:2} - {title}" } };

            var plan = Plan(sources, Array.Empty<PodcastLocalFile>(), routes, 2, _ => Array.Empty<string>());

            Assert.Equal(new[] { "g6", "g5" }, Guids(plan.Decision));
            Assert.False(PodcastFiling.NumbersFiles(routes));
        }

        /// <summary>
        /// A route that numbers files as they arrive ({number}) numbers by arrival; a back
        /// catalogue that takes two passes must arrive oldest first or the second pass's older
        /// episodes would be numbered after the first pass's newer ones.
        /// </summary>
        [Fact]
        public void NumberedFilesFollowTheOrderEpisodesCameOutOverManyPasses()
        {
            var sources = PodcastSources.Merge(new[] { (new PodcastFeedSource { Url = "https://feeds.example.invalid/own" }, (PodcastFeed?)new PodcastFeed { Title = "Show", Episodes = Feed(6) }) }, "Show");
            var routes = new[] { new PodcastRoute { Folder = "Bonus", Name = "{number} - {title}" } };
            var stems = new List<string>();

            var first = Plan(sources, Array.Empty<PodcastLocalFile>(), routes, 3, _ => stems.ToList());
            var named = first.Decision.Entries.ToDictionary(entry => entry.Guid, entry => first.Places[entry].Stem!);
            stems.AddRange(named.Values);
            var local = first.Decision.Entries.Select(entry => new PodcastLocalFile(named[entry.Guid], named[entry.Guid], entry.Guid)).ToArray();
            var second = Plan(sources, local, routes, 3, _ => stems.ToList());
            foreach (var entry in second.Decision.Entries)
            {
                named[entry.Guid] = second.Places[entry].Stem!;
            }

            Assert.Equal(
                new[] { "01 - Episode 1", "02 - Episode 2", "03 - Episode 3", "04 - Episode 4", "05 - Episode 5", "06 - Episode 6" },
                Enumerable.Range(1, 6).Select(n => named["g" + n]));
            Assert.True(PodcastFiling.NumbersFiles(routes));
            Assert.False(PodcastFiling.NumbersFiles(new[] { new PodcastRoute { Title = "x", Name = "{number} - {title}", Skip = true } }));
        }

        private static PodcastFetchPlanResult Plan(PodcastSources sources, IReadOnlyCollection<PodcastLocalFile> local, IReadOnlyList<PodcastRoute> routes, int most, Func<string, IReadOnlyCollection<string>> stemsIn)
        {
            return PodcastFetchPlanner.Plan(sources, local, "Show", Show, PodcastBackfill.Parse("all"), null, false, most, 0, null, null, Array.Empty<PodcastWantedEntry>(), routes, folder => Path.GetFileName(folder) == "Bonus" ? stemsIn(folder) : Array.Empty<string>());
        }
    }
}

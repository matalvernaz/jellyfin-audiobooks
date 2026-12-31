using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The feed list a listener's app shows (2026-10-09): which library episode holds
    /// each entry, entries held under names of somebody's own counted as held by an
    /// administrator's word, what the listener asked for, and the list's filters.
    /// </summary>
    public class PodcastHeldByTests
    {
        private const string Zyxx = "/media/podcasts/Mission to Zyxx";

        private static readonly DateTime _day1 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        private static readonly Guid _l06 = Guid.Parse("11111111-0000-0000-0000-000000000006");

        private static readonly Guid _ep3 = Guid.Parse("33333333-0000-0000-0000-000000000003");

        private static readonly PodcastFeedSource _public = new() { Url = "https://feeds.example.invalid/zyxx" };

        private static List<PodcastFeedEpisode> Feed()
        {
            var entries = Enumerable.Range(1, 5)
                .Select(n => new PodcastFeedEpisode
                {
                    Title = "Episode " + n,
                    Guid = "g" + n,
                    EnclosureUrl = "https://audio.example.invalid/" + n + ".mp3",
                    PublishedAt = _day1.AddDays(n * 10),
                    Duration = TimeSpan.FromMinutes(30 + n),
                    EpisodeType = "full",
                })
                .ToList();

            // The file here is "L06 - Season 2 Pre Finale - Crank the Dehumidifier - FT. Jon Gabrus":
            // no name or id ties it to this, and its length differs by 4 s.
            entries.Add(new PodcastFeedEpisode
            {
                Title = "L06: Crank the Dehumidifier [LIVE ft. Jon Gabrus]",
                Guid = "live6",
                EnclosureUrl = "https://audio.example.invalid/live6.mp3",
                PublishedAt = _day1.AddDays(25),
                Duration = TimeSpan.FromSeconds(2337),
                EpisodeType = "bonus",
            });
            return entries;
        }

        private static PodcastLocalFile[] Local() => new[]
        {
            new PodcastLocalFile("Episode 1", "Episode 1", "g1", TimeSpan.FromMinutes(31), Guid.Parse("11111111-0000-0000-0000-000000000001")),
            new PodcastLocalFile("Episode 3", "Episode 3", null, TimeSpan.FromMinutes(33), _ep3),
            new PodcastLocalFile("L06 - Season 2 Pre Finale - Crank the Dehumidifier - FT. Jon Gabrus", "L06 - Season 2 Pre Finale - Crank the Dehumidifier - FT. Jon Gabrus", null, TimeSpan.FromSeconds(2332.6), _l06),
            new PodcastLocalFile("Episode 4", null, null, null, null),
        };

        private static PodcastFetchPlanResult Plan(IReadOnlyDictionary<string, Guid>? heldBy, PodcastBackfill? order = null, PodcastLocalFile[]? local = null, bool follow = true)
        {
            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)new PodcastFeed { Title = "Mission To Zyxx", Episodes = Feed() }) }, "Mission to Zyxx");
            var routes = new[] { new PodcastRoute { Type = "bonus", Folder = "Live Shows" } };
            return PodcastFetchPlanner.Plan(sources, local ?? Local(), "Mission to Zyxx", Zyxx, order ?? PodcastBackfill.None, null, follow, 100, 0, null, null, Array.Empty<PodcastWantedEntry>(), routes, _ => Array.Empty<string>(), heldBy);
        }

        private static Dictionary<string, Guid> Said(string entry, Guid item) => new(StringComparer.Ordinal) { [entry] = item };

        [Fact]
        public void AnEntryHeldUnderAnotherNameIsNotHeldUntilAnAdministratorSaysSo()
        {
            var entries = Plan(null).Entries(Zyxx, Array.Empty<PodcastRoute>());

            var live = entries.Single(entry => entry.Id == "live6");
            Assert.False(live.Held);
            Assert.Null(live.ItemId);
        }

        [Fact]
        public void AnEntryAnAdministratorSaysAFileHoldsIsHeldByThatEpisode()
        {
            var plan = Plan(Said("live6", _l06), PodcastBackfill.Parse("all"));
            var entries = plan.Entries(Zyxx, Array.Empty<PodcastRoute>());

            var live = entries.Single(entry => entry.Id == "live6");
            Assert.True(live.Held);
            Assert.Equal(_l06.ToString("N"), live.ItemId);
            Assert.DoesNotContain(plan.Decision.Entries, entry => entry.Guid == "live6");
        }

        /// <summary>It says what a file is, not how far the feed has been followed: the entries before it still come.</summary>
        [Fact]
        public void AnAdministratorsWordNeverMovesTheCutOffForWhatIsNew()
        {
            // Held exactly: Episode 1 only (day 10). The listener's own file is said to hold Episode 4 (day 40):
            // were that a cut-off, Episodes 2 and 3 and the live show between them would never come.
            var local = new[] { Local()[0], Local()[2] };

            var plan = Plan(Said("g4", _l06), local: local);

            Assert.Equal(new[] { "g2", "live6", "g3", "g5" }, plan.Decision.Entries.Select(entry => entry.Guid));
        }

        [Fact]
        public void AnEpisodeThatIsGoneHoldsNothing()
        {
            var local = Local().Where(file => file.ItemId is not { } id || !id.Equals(_l06)).ToArray();
            var entries = Plan(Said("live6", _l06), local: local).Entries(Zyxx, Array.Empty<PodcastRoute>());

            Assert.False(entries.Single(entry => entry.Id == "live6").Held);
        }

        [Fact]
        public void AFileAnAdministratorPlacedTakesNoOtherEntryByName()
        {
            // The file is named like Episode 3 but the administrator says it is live6: Episode 3 is not held by it.
            var local = new[]
            {
                new PodcastLocalFile("Episode 1", "Episode 1", "g1", TimeSpan.FromMinutes(31), Guid.NewGuid()),
                new PodcastLocalFile("Episode 3", "Episode 3", null, TimeSpan.FromMinutes(33), _ep3),
            };

            var entries = Plan(Said("live6", _ep3), local: local).Entries(Zyxx, Array.Empty<PodcastRoute>());

            Assert.True(entries.Single(entry => entry.Id == "live6").Held);
            Assert.False(entries.Single(entry => entry.Id == "g3").Held);
        }

        [Fact]
        public void EveryHeldEntryNamesTheEpisodeHoldingIt()
        {
            var entries = Plan(null).Entries(Zyxx, Array.Empty<PodcastRoute>());

            Assert.Equal("11111111000000000000000000000001", entries.Single(entry => entry.Id == "g1").ItemId);
            Assert.Equal(_ep3.ToString("N"), entries.Single(entry => entry.Id == "g3").ItemId);

            // On disk, not yet in the library: held, and no episode to name yet.
            var fourth = entries.Single(entry => entry.Id == "g4");
            Assert.True(fourth.Held);
            Assert.Null(fourth.ItemId);
            Assert.Null(entries.Single(entry => entry.Id == "g5").ItemId);
        }

        [Fact]
        public void AskedByMeIsForAnEntryStillComingNotOneHere()
        {
            var entries = Plan(null).Entries(Zyxx, Array.Empty<PodcastRoute>(), id => id is "g2" or "g3");

            Assert.True(entries.Single(entry => entry.Id == "g2").AskedByMe);
            Assert.False(entries.Single(entry => entry.Id == "g3").AskedByMe);
            Assert.False(entries.Single(entry => entry.Id == "g5").AskedByMe);
        }

        [Fact]
        public void TheListCanBeNarrowedToWhatIsNotHereInOneFolder()
        {
            var routes = new[] { new PodcastRoute { Type = "bonus", Folder = "Live Shows" } };
            var entries = Plan(null).Entries(Zyxx, routes);

            var notHere = PodcastFetchPlanResult.Filter(entries, false, null, null);
            var live = PodcastFetchPlanResult.Filter(entries, null, "Live Shows", null);
            var own = PodcastFetchPlanResult.Filter(entries, false, string.Empty, false);

            Assert.Equal(new[] { "g5", "g2", "live6" }.OrderBy(id => id), notHere.Select(entry => entry.Id).OrderBy(id => id));
            Assert.Equal(new[] { "live6" }, live.Select(entry => entry.Id));
            Assert.Equal(new[] { "g5", "g2" }, own.Select(entry => entry.Id));
            Assert.Equal(entries.Count, PodcastFetchPlanResult.Filter(entries, null, null, null).Count);
        }

        [Fact]
        public void EntriesARuleKeepsOutCanBeLeftOut()
        {
            var routes = new[] { new PodcastRoute { Type = "bonus", Skip = true } };
            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)new PodcastFeed { Title = "Mission To Zyxx", Episodes = Feed() }) }, "Mission to Zyxx");
            var plan = PodcastFetchPlanner.Plan(sources, Local(), "Mission to Zyxx", Zyxx, PodcastBackfill.None, null, true, 100, 0, null, null, Array.Empty<PodcastWantedEntry>(), routes, _ => Array.Empty<string>());

            var shown = PodcastFetchPlanResult.Filter(plan.Entries(Zyxx, routes), false, null, false);

            Assert.DoesNotContain(shown, entry => entry.Id == "live6");
            Assert.Contains(shown, entry => entry.Id == "g5");
        }
    }
}

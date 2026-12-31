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
    /// A whole pass over a podcast with two feeds, the way Mission to Zyxx follows
    /// its public feed and its donor feed from 2026-10-05: what comes, from which
    /// feed, into which folder, under which name, and what the preview says.
    /// </summary>
    public class PodcastFetchPlannerTests
    {
        private const string Zyxx = "/media/podcasts/Mission to Zyxx";

        private static readonly DateTime _donorAdded = new(2026, 10, 5, 15, 0, 0, DateTimeKind.Utc);

        private static readonly PodcastFeedSource _public = new() { Url = "https://feeds.example.invalid/zyxx", Label = "Public" };

        private static readonly PodcastFeedSource _donor = new() { Url = "https://members.example.invalid/feeds/token/boco.rss", Label = "Donor", AddedAt = _donorAdded };

        private static readonly Dictionary<string, string[]> _folders = new()
        {
            ["Bonus Content"] = new[] { "14 - Hiatus - Mission to Fyxx", "15 - Hiatus - Mission to Gygs", "33 - D&D Actual Play - Larry and Booket Die", "37 - Donor Bonus - Blurbs for Derf" },
            ["Mailbag Episodes"] = new[] { "mailbag 1 - Season 2 Pre Finale", "Mailbag 4.5 - Zima - Season 3", "Mailbag 8 - Between Young Old Derf Chronicals Episodes 2 and 3" },
        };

        private static PodcastFeedEpisode Entry(string guid, string title, string date, string type = "bonus", int seconds = 1800)
        {
            return new PodcastFeedEpisode
            {
                Guid = guid,
                Title = title,
                EnclosureUrl = "https://audio.example.invalid/" + guid + ".mp3",
                EpisodeType = type,
                PublishedAt = DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal),
                Duration = TimeSpan.FromSeconds(seconds),
                Description = string.Empty,
            };
        }

        private static PodcastSources Sources()
        {
            var publicFeed = new PodcastFeed
            {
                Title = "Mission To Zyxx",
                Episodes = new[]
                {
                    Entry("p-larry", "Larry and Booket Die", "2026-09-03T10:00:00Z", seconds: 3151),
                    Entry("p-d06", "D06: The Morgue the Merrier", "2026-06-24T10:00:00Z", "full", 2605),
                    Entry("p-paradox", "The Paradox", "2025-03-26T10:00:00Z", seconds: 1344),
                },
            };
            var donorFeed = new PodcastFeed
            {
                Title = "Maximum Fun Bonus Content",
                Episodes = new[]
                {
                    // After the newest episode held, before the donor feed was added: not fetched unasked.
                    Entry("d-spoken", "Mission to Zyxx - A Spoken Word Special", "2026-09-20T10:00:00Z", seconds: 900),
                    Entry("89561fdf", "Mission to Zyxx - Blurbs for Derf", "2026-04-20T10:00:00Z", seconds: 1078),
                    Entry("be567708", "Mission to Zyxx - The Derfcast: Advice! (December to Be Member 2025 re-release)", "2025-12-19T10:00:00Z", seconds: 811),
                    Entry("46f44677", "Mission to Zyxx - The Derfcast: Advice!", "2025-03-17T10:00:00Z", seconds: 811),
                    Entry("E24287D9", "Mission to Zyxx - Zima Mailbag (post-MaxFunDrive 2019)", "2020-01-22T10:00:00Z", seconds: 1097),
                    Entry("2CAA3196", "Mission to Zyxx - Mailbag 1 (post-MaxFunDrive 2018)", "2019-02-06T10:00:00Z", seconds: 1153),
                },
            };

            return PodcastSources.Merge(new[] { (_public, (PodcastFeed?)publicFeed), (_donor, (PodcastFeed?)donorFeed) }, "Mission to Zyxx");
        }

        /// <summary>What the folders hold: four episodes the fetcher stamped, two of the listener's own under names of his.</summary>
        private static PodcastLocalFile[] Local() => new[]
        {
            new PodcastLocalFile("33 - D&D Actual Play - Larry and Booket Die", "33 - D&D Actual Play - Larry and Booket Die", "p-larry"),
            new PodcastLocalFile("D06 The Morgue the Merrier", "D06: The Morgue the Merrier", "p-d06"),
            new PodcastLocalFile("37 - Donor Bonus - Blurbs for Derf", "37 - Donor Bonus - Blurbs for Derf", "89561fdf"),
            new PodcastLocalFile("34 - Donor Bonus - The Derfcast - Advice!", "34 - Donor Bonus - The Derfcast: Advice!", "46f44677"),
            new PodcastLocalFile("Mailbag 4.5 - Zima - Season 3", "Mailbag 4.5 - Zima - Season 3", null),
            new PodcastLocalFile("mailbag 1 - Season 2 Pre Finale", "mailbag 1 - Season 2 Pre Finale", null),
        };

        private static PodcastRoute[] Routes() => new[]
        {
            new PodcastRoute { Feed = "Donor", Title = @"^(?:Mission to Zyxx - )?(.*\bmailbag\b.*?)(?:\s*\((?:post-)?MaxFunDrive \d{4}\))?$", Folder = "Mailbag Episodes", Name = "Mailbag {number} - {1}" },
            new PodcastRoute { Feed = "Donor", Title = @"^(?:Mission to Zyxx - )?(.+?)(?:\s*\((?:post-)?MaxFunDrive \d{4}\))?(?:\s*\(December to Be Member \d{4} re-release\))?$", Folder = "Bonus Content", Name = "{number} - Donor Bonus - {1}" },
            new PodcastRoute { Type = "bonus|trailer", Folder = "Bonus Content", Name = "{number} - {title}" },
        };

        private static IReadOnlyCollection<string> StemsIn(string folder)
        {
            return _folders.TryGetValue(Path.GetFileName(folder), out var stems) ? stems : Array.Empty<string>();
        }

        private static PodcastFetchPlanResult Plan(PodcastBackfill order, params PodcastWantedEntry[] wanted)
        {
            return PodcastFetchPlanner.Plan(Sources(), Local(), "Mission to Zyxx", Zyxx, order, new DateTime(2026, 9, 30, 11, 49, 45, DateTimeKind.Utc), true, 100, 0, null, null, wanted, Routes(), StemsIn);
        }

        [Fact]
        public void FollowingBothFeedsFetchesNothingTheListenerHasOrTheDonorFeedHadBeforeItWasAdded()
        {
            var plan = Plan(PodcastBackfill.None);

            Assert.Empty(plan.Decision.Entries);
            Assert.Equal(8, plan.Sources.Entries.Count);
        }

        [Fact]
        public void TheBackCatalogueComesFromThePublicFeedOnly()
        {
            var plan = Plan(PodcastBackfill.Parse("all"));

            // The listener's donor copies are under names of his own; asking for "all" must not bring them again.
            var entry = Assert.Single(plan.Decision.Entries);
            Assert.Equal("p-paradox", entry.Guid);
        }

        [Fact]
        public void EntriesAskedForComeWithTheirPlacesAndTheRoutesFileTheRest()
        {
            var plan = Plan(
                PodcastBackfill.None,
                new PodcastWantedEntry { Id = "p-paradox", Folder = "Bonus Content", Name = "14.5 - Hiatus - The Paradox" },
                new PodcastWantedEntry { Id = "d-spoken" });

            var described = plan.Describe(Zyxx);

            Assert.Equal(new[] { "p-paradox", "d-spoken" }, described.Select(entry => entry.Id));
            var paradox = described[0];
            Assert.Equal("Bonus Content", paradox.Folder);
            Assert.Equal("14.5 - Hiatus - The Paradox", paradox.FileName);
            Assert.Equal("14.5 - Hiatus - The Paradox", paradox.ShownName);
            Assert.Equal("Public", paradox.Feed);
            Assert.Equal(PodcastFetchPlan.WhyAskedFor, paradox.Why);
            var spoken = described[1];
            Assert.Equal("Bonus Content", spoken.Folder);
            Assert.Equal("38 - Donor Bonus - A Spoken Word Special", spoken.FileName);
            Assert.Equal("Donor", spoken.Feed);
        }

        [Fact]
        public void TheFetchDownloadsExactlyWhatThePreviewShows()
        {
            var plan = Plan(PodcastBackfill.None, new PodcastWantedEntry { Id = "p-paradox", Folder = "Bonus Content", Name = "14.5 - Hiatus - The Paradox" });

            // The fetcher downloads plan.Decision.Entries into plan.Places; the preview describes the same two.
            var described = plan.Describe(Zyxx);
            Assert.Equal(plan.Decision.Entries.Select(entry => entry.Key), described.Select(entry => entry.Id));
            foreach (var entry in plan.Decision.Entries)
            {
                var place = plan.Places[entry];
                var shown = described.Single(item => item.Id == entry.Key);
                Assert.Equal(place.Stem, shown.FileName);
                Assert.Equal(Path.GetRelativePath(Zyxx, place.Folder), shown.Folder);
            }
        }

        [Fact]
        public void ASkippingRouteKeepsTrailersOutOfTheBackCatalogueAndTheCountSaysSo()
        {
            var routes = new[] { new PodcastRoute { Type = "trailer", Skip = true } }.Concat(Routes()).ToArray();
            var sources = Sources();
            var trailer = new PodcastFeedEpisode { Guid = "p-trailer", Title = "Season 6 Trailer", EnclosureUrl = "https://audio.example.invalid/t.mp3", EpisodeType = "trailer", PublishedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), Duration = TimeSpan.FromSeconds(120) };
            var withTrailer = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)new PodcastFeed { Title = "Zyxx", Episodes = sources.Entries.Where(entry => sources.LabelOf(entry) == "Public").Append(trailer).ToList() }) }, "Mission to Zyxx");

            var plan = PodcastFetchPlanner.Plan(withTrailer, Local(), "Mission to Zyxx", Zyxx, PodcastBackfill.Parse("all"), null, true, 100, 0, null, null, Array.Empty<PodcastWantedEntry>(), routes, StemsIn);

            Assert.Equal(new[] { "p-trailer" }, plan.Excluded.Select(entry => entry.Guid));
            Assert.DoesNotContain(plan.Decision.Entries, entry => entry.Guid == "p-trailer");
            Assert.Contains(plan.Decision.Entries, entry => entry.Guid == "p-paradox");
        }

        [Fact]
        public void TheEntriesListSaysWhatIsHereKeptOutAndComing()
        {
            var routes = new[] { new PodcastRoute { Type = "trailer", Skip = true } }.Concat(Routes()).ToArray();
            var trailer = new PodcastFeedEpisode { Guid = "p-trailer", Title = "Season 6 Trailer", EnclosureUrl = "https://audio.example.invalid/t.mp3", EpisodeType = "trailer", PublishedAt = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), Duration = TimeSpan.FromSeconds(120) };
            var baseSources = Sources();
            var publicEntries = baseSources.Entries.Where(entry => baseSources.LabelOf(entry) == "Public").Append(trailer).ToList();
            var donorEntries = baseSources.Entries.Where(entry => baseSources.LabelOf(entry) == "Donor").ToList();
            var sources = PodcastSources.Merge(new[] { (_public, (PodcastFeed?)new PodcastFeed { Title = "Zyxx", Episodes = publicEntries }), (_donor, (PodcastFeed?)new PodcastFeed { Title = "Bonus", Episodes = donorEntries }) }, "Mission to Zyxx");

            var plan = PodcastFetchPlanner.Plan(sources, Local(), "Mission to Zyxx", Zyxx, PodcastBackfill.None, null, true, 100, 0, null, null, Array.Empty<PodcastWantedEntry>(), routes, StemsIn);
            var entries = plan.Entries(Zyxx, routes);

            Assert.Equal(sources.Entries.Count, entries.Count);
            Assert.Equal("p-trailer", entries[0].Id);
            Assert.True(entries[0].Excluded);
            Assert.False(entries[0].Coming);
            var larry = entries.Single(entry => entry.Id == "p-larry");
            Assert.True(larry.Held);
            Assert.Equal("Public", larry.Feed);
            var paradox = entries.Single(entry => entry.Id == "p-paradox");
            Assert.False(paradox.Held);
            Assert.False(paradox.Coming);
            Assert.Equal("Bonus Content", paradox.Folder);
            Assert.Equal(1344, paradox.RunTimeSeconds);
            var spoken = entries.Single(entry => entry.Id == "d-spoken");
            Assert.Equal("Donor", spoken.Feed);
            Assert.Equal("Bonus Content", spoken.Folder);
        }

        [Fact]
        public void AnEntryNoRouteNamesIsPreviewedUnderTheNameItWouldGet()
        {
            var plan = PodcastFetchPlanner.Plan(Sources(), Local(), "Mission to Zyxx", Zyxx, PodcastBackfill.None, null, true, 100, 0, null, null, new[] { new PodcastWantedEntry { Id = "p-paradox" } }, Array.Empty<PodcastRoute>(), StemsIn);

            var paradox = Assert.Single(plan.Describe(Zyxx));
            Assert.Equal(string.Empty, paradox.Folder);
            Assert.False(string.IsNullOrWhiteSpace(paradox.FileName));
            Assert.Contains("Paradox", paradox.FileName, StringComparison.Ordinal);
            Assert.Null(paradox.ShownName);
        }
    }
}

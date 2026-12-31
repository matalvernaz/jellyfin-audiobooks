using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Routes that file by season and episode ("Season {season}", "{episode:2} - {title}"),
    /// a podcast's own folder as ".", and the folder names Jellyfin would skip.
    /// </summary>
    public class PodcastFilingSeasonsTests
    {
        private const string Root = "/media/podcasts/Some Show";

        private static readonly PodcastRoute[] _bySeason =
        {
            new() { Type = "trailer", Skip = true },
            new() { Folder = "Season {season}", Name = "{episode:2} - {title}", KeepFeedTitle = true },
            new() { Folder = "Season {season}", Name = "{title}", KeepFeedTitle = true },
            new() { Folder = ".", Name = "{title}", KeepFeedTitle = true },
        };

        private static PodcastFeedEpisode Entry(string title, int? season, int? episode, int day, string type = "full")
        {
            return new PodcastFeedEpisode
            {
                Title = title,
                Guid = title,
                SeasonNumber = season,
                EpisodeNumber = episode,
                EpisodeType = type,
                PublishedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day),
            };
        }

        private static Dictionary<string, (string Folder, string? Stem)> Filed(IReadOnlyList<PodcastRoute> routes, List<PodcastFeedEpisode> entries)
        {
            var seasons = PodcastFiling.Seasons(entries);
            var places = PodcastFiling.Place(routes, entries, Root, _ => Array.Empty<string>(), null, null, seasons);
            var filed = new Dictionary<string, (string Folder, string? Stem)>(StringComparer.Ordinal);
            foreach (var (entry, place) in places)
            {
                var folder = Path.GetRelativePath(Root, place.Folder);
                filed[entry.Title] = (folder == "." ? string.Empty : folder, place.Stem);
            }

            return filed;
        }

        [Fact]
        public void ASeasonNeverGoesBackwards()
        {
            var entries = new List<PodcastFeedEpisode>
            {
                Entry("One", 1, 1, 0),
                Entry("Two", 2, 1, 10),
                Entry("Stray", 1, 175, 20),
                Entry("Untagged", null, null, 30),
                Entry("Three", 3, 1, 40),
            };

            var seasons = PodcastFiling.Seasons(entries);

            Assert.Equal(new int?[] { 1, 2, 2, 2, 3 }, entries.Select(entry => seasons[entry]).ToArray());
        }

        [Fact]
        public void ATrailerTaggedWithNextSeasonDoesNotMoveTheEpisodesAfterIt()
        {
            var entries = new List<PodcastFeedEpisode>
            {
                Entry("One", 1, 1, 0),
                Entry("Season Two Trailer", 2, null, 5, "trailer"),
                Entry("Untagged Bonus", null, null, 6, "bonus"),
                Entry("Late One", 1, 2, 7),
                Entry("Two", 2, 1, 20),
            };

            var seasons = PodcastFiling.Seasons(entries);

            Assert.Equal(new int?[] { 1, 2, 1, 1, 2 }, entries.Select(entry => seasons[entry]).ToArray());
        }

        [Fact]
        public void EntriesOutAtTheSameMomentAreReadAgainstWhatCameBefore()
        {
            var entries = new List<PodcastFeedEpisode> { Entry("Earlier", 1, 1, 0), Entry("Same A", 3, 1, 9), Entry("Same B", 2, 1, 9) };

            var seasons = PodcastFiling.Seasons(entries);

            Assert.Equal(3, seasons[entries[1]]);
            Assert.Equal(2, seasons[entries[2]]);
        }

        [Fact]
        public void AnUndatedEntryIsTakenAtItsWord()
        {
            var undated = new PodcastFeedEpisode { Title = "Undated", Guid = "u", SeasonNumber = 1 };
            var entries = new List<PodcastFeedEpisode> { Entry("Five", 5, 1, 0), undated };

            Assert.Equal(1, PodcastFiling.Seasons(entries)[undated]);
        }

        [Fact]
        public void SeasonAndEpisodeFillTheFolderAndTheName()
        {
            var entries = new List<PodcastFeedEpisode>
            {
                Entry("The Stairwell", 1, 1, 0),
                Entry("Anti-Meme", 1, 2, 7),
                Entry("A Special", 2, null, 14),
                Entry("Stray: \"Old Tag\"", 1, 161, 20),
                Entry("No Season At All", null, 3, -1),
                Entry("Coming Soon", 2, null, 13, "trailer"),
            };

            var filed = Filed(_bySeason, entries);

            Assert.Equal(("Season 1", "01 - The Stairwell"), filed["The Stairwell"]);
            Assert.Equal(("Season 1", "02 - Anti-Meme"), filed["Anti-Meme"]);
            Assert.Equal(("Season 2", "A Special"), filed["A Special"]);
            Assert.Equal(("Season 2", "161 - Stray - 'Old Tag'"), filed["Stray: \"Old Tag\""]);
            Assert.Equal((string.Empty, "No Season At All"), filed["No Season At All"]);
            Assert.False(filed.ContainsKey("Coming Soon"));
        }

        [Fact]
        public void ARouteThatCannotFillItsFolderLetsTheNextRouteDecideIncludingASkip()
        {
            var routes = new PodcastRoute[]
            {
                new() { Folder = "Season {season}", Name = "{title}" },
                new() { Title = "promo", Skip = true },
                new() { Folder = "Unsorted", Name = "{title}" },
            };
            // Out before any season began, so neither has one to inherit.
            var unseasoned = Entry("A Promo With No Season", null, null, 0);
            var plain = Entry("Just An Episode", null, null, 1);
            var seasoned = Entry("A Promo In Season", 1, 1, 2);
            var entries = new List<PodcastFeedEpisode> { seasoned, unseasoned, plain };
            var seasons = PodcastFiling.Seasons(entries);

            var excluded = PodcastFiling.Excluded(routes, entries, null, seasons);
            var filed = Filed(routes, entries);

            Assert.Equal(new[] { unseasoned }, excluded.ToArray());
            Assert.Equal("Season 1", filed["A Promo In Season"].Folder);
            Assert.False(filed.ContainsKey("A Promo With No Season"));
            Assert.Equal("Unsorted", filed["Just An Episode"].Folder);
        }

        [Fact]
        public void AWidthPadsAGroupAndASeason()
        {
            var routes = new PodcastRoute[] { new() { Title = @"^Part (\d+): (.+)$", Folder = "Season {season:2}", Name = "{1:3} - {2}" } };
            var entries = new List<PodcastFeedEpisode> { Entry("Part 7: Seven", 4, 7, 0) };

            Assert.Equal(("Season 04", "007 - Seven"), Filed(routes, entries)["Part 7: Seven"]);
        }

        [Fact]
        public void TheEntriesListSaysWhichSeasonFolderEachWouldGoIn()
        {
            var entries = new List<PodcastFeedEpisode> { Entry("One", 1, 1, 0), Entry("Stray", 1, 9, 10), Entry("Two", 2, 1, 5) };
            var seasons = PodcastFiling.Seasons(entries);

            var route = PodcastFiling.FirstMatch(_bySeason, entries[1], null, seasons).Route;

            Assert.Equal("Season 2", PodcastFiling.FolderOf(route, entries[1], PodcastFiling.SeasonOf(entries[1], seasons), Root));
            Assert.Equal(string.Empty, PodcastFiling.FolderOf(_bySeason[3], entries[0], 1, Root));
        }

        [Theory]
        [InlineData("Interviews")]
        [InlineData("Bonus/Behind The Scenes")]
        [InlineData("extras")]
        [InlineData("Trailers")]
        public void AFolderJellyfinSkipsIsRefused(string folder)
        {
            var thrown = Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Folder = folder } }));
            Assert.Contains("Jellyfin skips", thrown.Message, StringComparison.Ordinal);

            Assert.Throws<ArgumentException>(() => PodcastFiling.ValidatePlacement(new PodcastWantedEntry { Id = "x", Folder = folder }));
        }

        [Theory]
        [InlineData("Season {title}")]
        [InlineData("Season {number}")]
        [InlineData("Season {season:7}")]
        [InlineData("Season: {season}")]
        public void AFolderWithAnythingButSeasonAndEpisodeIsRefused(string folder)
        {
            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Folder = folder } }));
        }

        [Theory]
        [InlineData("{title:2}")]
        [InlineData("{number:3} - {title}")]
        [InlineData("{episode:0} - {title}")]
        [InlineData("{episode:12} - {title}")]
        public void ANameWithAWidthWhereNoneFitsIsRefused(string name)
        {
            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Folder = "Somewhere", Name = name } }));
        }

        [Fact]
        public void ThePodcastsOwnFolderAndTheNewTokensPass()
        {
            PodcastFiling.Validate(_bySeason);
            PodcastFiling.Validate(new[] { new PodcastRoute { Folder = "Season {season:2}/Part {episode}", Name = "S{season:2}E{episode:2} - {title}" } });
            PodcastFiling.ValidatePlacement(new PodcastWantedEntry { Id = "x", Folder = "." });
            Assert.Throws<ArgumentException>(() => PodcastFiling.ValidatePlacement(new PodcastWantedEntry { Id = "x", Folder = "Season {season}" }));
        }

        [Fact]
        public void EveryRouteStoredBeforeTheseRulesStillPasses()
        {
            // Mission to Zyxx's routes, as they were set on 2026-10-05.
            PodcastFiling.Validate(PodcastFilingTests.ZyxxRoutes());
        }

        [Fact]
        public void TheSkippedFolderNamesAreJellyfinsOwn()
        {
            var jellyfins = new NamingOptions().AllExtrasTypesFolderNames.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            Assert.True(jellyfins.SetEquals(PodcastFiling.ExtrasFolderNames), "NamingOptions changed its extras folders: " + string.Join(", ", jellyfins.Order(StringComparer.Ordinal)));
        }
    }
}

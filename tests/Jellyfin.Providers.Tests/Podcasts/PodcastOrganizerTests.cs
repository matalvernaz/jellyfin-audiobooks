using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The folders a newly added podcast is sorted into. The fixtures are three
    /// real feeds as they stood on 2026-10-06 (date, season, episode, kind and
    /// title of every entry), three podcasts somebody had sorted by hand, which
    /// these folders are checked against.
    /// </summary>
    public class PodcastOrganizerTests
    {
        /// <summary>
        /// A real feed's entries, from its fixture.
        /// </summary>
        /// <param name="name">The fixture's name: midnight-burger, scp-archives or magnus-archives.</param>
        /// <returns>The entries, oldest first.</returns>
        internal static List<PodcastFeedEpisode> Feed(string name)
        {
            var entries = new List<PodcastFeedEpisode>();
            var line = 0;
            foreach (var row in File.ReadAllLines(Path.Combine("Test Data", "Podcasts", name + ".tsv")))
            {
                line++;
                var cells = row.Split('\t');
                entries.Add(new PodcastFeedEpisode
                {
                    Guid = name + "-" + line.ToString(CultureInfo.InvariantCulture),
                    PublishedAt = cells[0].Length == 0 ? null : DateTime.Parse(cells[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                    SeasonNumber = cells[1].Length == 0 ? null : int.Parse(cells[1], CultureInfo.InvariantCulture),
                    EpisodeNumber = cells[2].Length == 0 ? null : int.Parse(cells[2], CultureInfo.InvariantCulture),
                    EpisodeType = cells[3].Length == 0 ? null : cells[3],
                    Title = cells[4],
                });
            }

            return entries;
        }

        // How a plan's routes sort a feed: the plan, how many entries its routes
        // keep out, and how many of the rest each folder gets ("" for the
        // podcast's own folder).
        private static (PodcastOrganizePlan Plan, int Skipped, Dictionary<string, int> Folders) Sort(List<PodcastFeedEpisode> feed, string podcastName)
        {
            var plan = PodcastOrganizer.Plan(feed, podcastName);
            var seasons = PodcastFiling.Seasons(feed);
            var excluded = new HashSet<PodcastFeedEpisode>(PodcastFiling.Excluded(plan.Routes, feed, null, seasons), ReferenceEqualityComparer.Instance);
            var shown = feed.Where(entry => !excluded.Contains(entry)).ToList();
            var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "organizer-tests", podcastName));
            var places = PodcastFiling.Place(plan.Routes, shown, root, _ => Array.Empty<string>(), null, null, seasons);
            var folders = shown
                .GroupBy(entry => places.TryGetValue(entry, out var place) ? Path.GetRelativePath(root, place.Folder) : ".", StringComparer.Ordinal)
                .ToDictionary(group => group.Key == "." ? string.Empty : group.Key, group => group.Count(), StringComparer.Ordinal);
            return (plan, excluded.Count, folders);
        }

        // Where each entry would be filed, by title, from the routes the plan wrote.
        private static Dictionary<string, (string Folder, string? Stem)> Filed(List<PodcastFeedEpisode> feed, string podcastName)
        {
            var plan = PodcastOrganizer.Plan(feed, podcastName);
            var seasons = PodcastFiling.Seasons(feed);
            var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "organizer-tests", podcastName));
            var places = PodcastFiling.Place(plan.Routes, feed, root, _ => Array.Empty<string>(), null, null, seasons);
            var filed = new Dictionary<string, (string Folder, string? Stem)>(StringComparer.Ordinal);
            foreach (var (entry, place) in places)
            {
                var folder = Path.GetRelativePath(root, place.Folder);
                filed[entry.Title] = (folder == "." ? string.Empty : folder, place.Stem);
            }

            return filed;
        }

        [Fact]
        public void MidnightBurgerGetsItsSpinOffsSeasonsAndBonusFolders()
        {
            var (plan, skipped, folders) = Sort(Feed("midnight-burger"), "Midnight Burger");

            // Three trailers out ("Patreon Announcement!", "Trailer: Midnight
            // Burger", "Midnight Burger Returns in the Fall!!"), the other 104 in.
            Assert.Equal(3, skipped);
            Assert.Equal(104, folders.Values.Sum());
            Assert.True(plan.BySeason);
            Assert.Equal(
                new Dictionary<string, int>
                {
                    ["Bonus"] = 12,
                    ["Interludes"] = 3,
                    ["Omega Station"] = 3,
                    ["Season 1"] = 10,
                    ["Season 2"] = 10,
                    ["Season 3"] = 12,
                    ["Season 4"] = 12,
                    ["Season 5"] = 12,
                    ["Welcome to the Horizon"] = 21,
                    ["Young Leif"] = 9,
                },
                folders);
        }

        [Fact]
        public void MidnightBurgersChaptersKeepTheirOwnNumberedTitles()
        {
            var filed = Filed(Feed("midnight-burger"), "Midnight Burger");

            Assert.Equal(("Season 1", "Chapter 1 - The Transdimensional Haboob"), filed["Chapter 1: The Transdimensional Haboob"]);
            Assert.Equal(("Season 5", "Chapter 56 - Party at the Sheep's Eye"), filed["Chapter 56: Party at the Sheep's Eye"]);

            // The spin-off, both of its numbering styles, in one folder, and a
            // chapter named after it stays a chapter.
            Assert.Equal("Welcome to the Horizon", filed["Welcome to the Horizon Part 1: Relentless Rick"].Folder);
            Assert.Equal("Welcome to the Horizon", filed["Welcome to the Horizon 2.10: The Astral Sea"].Folder);
            Assert.Equal("Season 3", filed["Chapter 31: Welcome to the Horizon"].Folder);
            Assert.Equal(("Young Leif", "Young Leif Part 1 - Bertiluna"), filed["Young Leif Part 1: Bertiluna"]);
            Assert.Equal("Interludes", filed["Midnight Burger Interludes Part 2: Life in the Triad"].Folder);
            Assert.Equal("Bonus", filed["Patreon Drop! Shift Notes Chapter 38: Welcome to the Triad"].Folder);
        }

        [Fact]
        public void ScpArchivesGetsItsSeriesAndNumbersItsEpisodes()
        {
            var feed = Feed("scp-archives");
            var plan = PodcastOrganizer.Plan(feed, "SCP Archives");
            Assert.Equal(new[] { "Class of '76", "Serapis", "Situationally Comedic Persons" }, plan.Series.Order(StringComparer.Ordinal).ToArray());

            var filed = Filed(feed, "SCP Archives");

            // SCP numbers are designations, not a running order: the feed's
            // episode number goes first.
            Assert.Equal(("Season 1", "01 - SCP-087 - 'The Stairwell'"), filed["SCP-087: \"The Stairwell\""]);

            // A story in parts is one story in its season, not a series.
            Assert.Equal("Season 3", filed["SCP-1730: \"Part One\""].Folder);
            Assert.Equal("Season 3", filed["SCP-1730: \"Part Four\""].Folder);
            Assert.DoesNotContain(Folders(plan), folder => folder.StartsWith("SCP", StringComparison.Ordinal));

            // One part is not a series.
            Assert.DoesNotContain("Case of the Phantom Bicycle", plan.Series);
        }

        [Fact]
        public void ScpArchivesStraySeasonOneTagsAreFiledInTheSeasonTheyCameOutIn()
        {
            var feed = Feed("scp-archives");
            var filed = Filed(feed, "SCP Archives");

            // The feed tags a dozen 2022-2024 episodes season 1.
            Assert.Equal(1, feed.Single(entry => entry.Title == "SCP-3673: \"But When The Door is Closed\"").SeasonNumber);
            Assert.Equal("Season 5", filed["SCP-3673: \"But When The Door is Closed\""].Folder);
            Assert.Equal("Season 7", filed["SCP-7432: \"K is for Keystone\" - Part One"].Folder);
            Assert.Equal("Season 7", filed["SCP-7432: \"K is for Keystone\" - Part Two"].Folder);
            Assert.Equal("Class of '76", filed["Class of '76 - Part Nine"].Folder);

            var late = feed.Where(entry => entry.PublishedAt > new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc) && filed.ContainsKey(entry.Title)).ToList();
            Assert.NotEmpty(late);
            Assert.DoesNotContain(late, entry => filed[entry.Title].Folder == "Season 1");
        }

        [Fact]
        public void TheMagnusArchivesGetsItsSpinOffsAndActualPlaysButKeepsItsQAndAsInSeason()
        {
            var feed = Feed("magnus-archives");
            var plan = PodcastOrganizer.Plan(feed, "The Magnus Archives");

            Assert.Contains("The Magnus Protocol", plan.Series);
            Assert.Contains("Rusty Fears", plan.Series);
            Assert.Contains("Duskhollow PD", plan.Series);
            Assert.Contains("Camp Flying Moose", plan.Series);
            Assert.Contains("The Lost Tapes", plan.Series);

            var filed = Filed(feed, "The Magnus Archives");
            Assert.Equal(("Season 1", "MAG 1 Angler Fish"), filed["MAG 1 Angler Fish"]);
            Assert.Equal("Season 2", filed["MAG 80.1 - Season 2 Q+A Part 1"].Folder);
            Assert.Equal("Season 5", filed["MAG Season 5 Q&A - Part 2"].Folder);
            Assert.DoesNotContain(plan.Series, series => series.StartsWith("Season", StringComparison.Ordinal));
            Assert.Equal("The Magnus Protocol", filed["The Magnus Protocol 1 – First Shift"].Folder);
            Assert.Equal("The Magnus Protocol", filed["The Magnus Protocol Season 1 QnA"].Folder);
            Assert.Equal("Duskhollow PD", filed["MAG Duskhollow PD - Part 2"].Folder);
            Assert.Equal("Rusty Fears", filed["Rusty Fears 6 - Hollow by Sam Lazure"].Folder);
        }

        [Fact]
        public void NoFolderIsOneJellyfinSkips()
        {
            foreach (var (name, podcast) in new[] { ("midnight-burger", "Midnight Burger"), ("scp-archives", "SCP Archives"), ("magnus-archives", "The Magnus Archives") })
            {
                var plan = PodcastOrganizer.Plan(Feed(name), podcast);
                PodcastFiling.Validate(plan.Routes);
                Assert.DoesNotContain(Folders(plan), folder => PodcastFiling.ExtrasFolderNames.Contains(folder));
            }
        }

        [Fact]
        public void ASeriesNamedLikeAFolderJellyfinSkipsGetsAnotherName()
        {
            var feed = Enumerable.Range(1, 4)
                .Select(part => Entry("Interviews Part " + part.ToString(CultureInfo.InvariantCulture) + ": Guest", 1, part, new DateTime(2025, 1, part, 0, 0, 0, DateTimeKind.Utc)))
                .Concat(Enumerable.Range(1, 10).Select(number => Entry("Episode " + number.ToString(CultureInfo.InvariantCulture) + ": Story", 1, number + 4, new DateTime(2025, 2, number, 0, 0, 0, DateTimeKind.Utc))))
                .ToList();

            var plan = PodcastOrganizer.Plan(feed, "Some Show");

            Assert.Equal(new[] { "Interviews Episodes" }, plan.Series.ToArray());
            PodcastFiling.Validate(plan.Routes);
        }

        [Fact]
        public void AWordAndANumberIsNotASeries()
        {
            var feed = new List<PodcastFeedEpisode>
            {
                Entry("Top 10: Haunted Houses", null, 1, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                Entry("Top 5: Cursed Objects", null, 2, new DateTime(2025, 1, 8, 0, 0, 0, DateTimeKind.Utc)),
                Entry("Top 20: Lost Ships", null, 3, new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc)),
                Entry("The Lighthouse", null, 4, new DateTime(2025, 1, 22, 0, 0, 0, DateTimeKind.Utc)),
            };

            // Enough else that three lists are no more than half the show, so
            // only the one-word rule stands between them and a folder.
            // Three of twelve: too few for "Top" to be the show's own word.
            var others = new[] { "The Quiet House", "Lost at Sea", "A Long Night", "Under the Bridge", "The Last Train", "Fog", "Salt", "The Orchard" };
            feed.AddRange(others.Select((title, index) => Entry(title, null, 5 + index, new DateTime(2025, 2, 1 + index, 0, 0, 0, DateTimeKind.Utc))));

            var plan = PodcastOrganizer.Plan(feed, "Strange Lists");

            Assert.Empty(plan.Series);
            Assert.False(plan.BySeason);
        }

        [Fact]
        public void AStoryInPartsUnderTheShowsOwnNumberIsNotASeries()
        {
            // "MAG 175 - Double Feature Part 1" to 3 is one episode of The
            // Magnus Archives in three parts, filed with its season.
            var feed = Enumerable.Range(170, 10)
                .Select(number => Entry("MAG " + number.ToString(CultureInfo.InvariantCulture) + " - A Statement", 5, number, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(7 * (number - 170))))
                .Concat(Enumerable.Range(1, 3).Select(part => Entry("MAG 175 - Double Feature Part " + part.ToString(CultureInfo.InvariantCulture), 5, null, new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(part))))
                .ToList();

            var plan = PodcastOrganizer.Plan(feed, "The Magnus Archives");

            Assert.Empty(plan.Series);
        }

        [Theory]
        [InlineData("Mini-Stories: Volume {0}", "Mini-Stories")]
        [InlineData("Rudyard Ruins Everything - A Very Mini Series - DAY {0}", "Rudyard Ruins Everything - A Very Mini Series")]
        [InlineData("The Lost Tapes, Tape {0} - Are You Scared?", "The Lost Tapes")]
        public void TheWordThatCountsASeriesIsNotPartOfItsName(string title, string folder)
        {
            var feed = Enumerable.Range(1, 4)
                .Select(part => Entry(string.Format(CultureInfo.InvariantCulture, title, part), null, null, new DateTime(2025, 3, part, 0, 0, 0, DateTimeKind.Utc)))
                .Concat(new[] { "The Quiet House", "Lost at Sea", "A Long Night", "Under the Bridge", "The Last Train", "Fog", "Salt", "The Orchard" }
                    .Select((other, index) => Entry(other, null, null, new DateTime(2025, 1, 1 + index, 0, 0, 0, DateTimeKind.Utc))))
                .ToList();

            var plan = PodcastOrganizer.Plan(feed, "Some Show");

            Assert.Equal(new[] { folder }, plan.Series.ToArray());
            Assert.Equal(folder, Filed(feed, "Some Show")[string.Format(CultureInfo.InvariantCulture, title, 2)].Folder);
        }

        [Fact]
        public void APodcastWithoutSeasonsStaysInItsOwnFolderNumbered()
        {
            var feed = Enumerable.Range(1, 120)
                .Select(number => Entry("A Story About Number " + number.ToString(CultureInfo.InvariantCulture), null, number, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(7 * number)))
                .ToList();

            var (plan, _, folders) = Sort(feed, "Weekly Stories");

            Assert.False(plan.BySeason);
            var only = Assert.Single(folders);
            Assert.Equal(string.Empty, only.Key);
            Assert.Equal(120, only.Value);
            Assert.Equal("001 - A Story About Number 1", Filed(feed, "Weekly Stories")["A Story About Number 1"].Stem);
        }

        [Fact]
        public void AnEpisodeWithoutANumberGoesBesideTheNumberedOnesUnderItsTitle()
        {
            var feed = Enumerable.Range(1, 10)
                .Select(number => Entry("Story " + (char)('A' + number), 1 + (number / 6), number, new DateTime(2024, 1, number, 0, 0, 0, DateTimeKind.Utc)))
                .Append(Entry("A Special With No Number", 2, null, new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc)))
                .ToList();

            var filed = Filed(feed, "Lettered");

            Assert.Equal(("Season 1", "01 - Story B"), filed["Story B"]);
            Assert.Equal(("Season 2", "A Special With No Number"), filed["A Special With No Number"]);
        }

        [Fact]
        public void TheSkipRoutesAreTheOnesEchoFinsSwitchLooksFor()
        {
            var plan = PodcastOrganizer.Plan(Feed("midnight-burger"), "Midnight Burger");

            var trailers = plan.Routes[0];
            Assert.True(trailers.Skip);
            Assert.Equal("trailer", trailers.Type);
            Assert.Null(trailers.Title);
            var announcements = plan.Routes[1];
            Assert.True(announcements.Skip);
            Assert.Equal(@"\bannounc", announcements.Title);
            Assert.Null(announcements.Type);
        }

        private static IEnumerable<string> Folders(PodcastOrganizePlan plan)
        {
            return plan.Routes.Where(route => !route.Skip && route.Folder is not null).Select(route => route.Folder!);
        }

        private static PodcastFeedEpisode Entry(string title, int? season, int? episode, DateTime published)
        {
            return new PodcastFeedEpisode
            {
                Title = title,
                Guid = title,
                SeasonNumber = season,
                EpisodeNumber = episode,
                EpisodeType = "full",
                PublishedAt = published,
            };
        }
    }
}

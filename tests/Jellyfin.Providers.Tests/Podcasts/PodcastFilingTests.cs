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
    /// Where a filed podcast's new episodes go and what they are called. The
    /// fixtures are Mission to Zyxx as it stood on 2026-10-05: its folders'
    /// file names, and the twelve entries its feed had that the folders did not,
    /// with the opening of each one's show notes as the feed gives it.
    /// </summary>
    public class PodcastFilingTests
    {
        private const string Zyxx = "/media/podcasts/Mission to Zyxx";

        private static readonly Dictionary<string, string[]> _folders = new()
        {
            ["Bonus Content"] = new[]
            {
                "01 - Season 2 Pre Finale - X-Marse in Zistarkitarn",
                "02 - Between Seasons 3 and 4 - Cube2Cube",
                "09 - Middel of Season 5 - A BIG DITTY",
                "14 - Hiatus - Mission to Fyxx",
                "21 - D&D Actual Play - Mission to D-Syxx",
                "22 - D&D Actual Play - Extras - The Legumies Get the Loot Gimmes",
                "23 - D&D Actual Play - The Mossborn Identity",
            },
            ["The Young Old Derf Chronicals"] = new[]
            {
                "D01 The Derfect Crime", "D02 Beefer Madness", "D03 The Fresh Princeling", "D04 The Role of a Lietime",
            },
            ["Mailbag Episodes"] = new[]
            {
                "mailbag 1 - Season 2 Pre Finale", "mailbag 2 - Season 2 Pre Finale", "Mailbag 3 - Season 2 Pre Finale",
                "Mailbag 4 - Season 2 Pre Finale", "Mailbag 4.5 - Zima - Season 3", "Mailbag 5 - Between Seasons 3 and 4",
                "Mailbag 6 - Season 4 - Live on Youtube", "Mailbag 7 - Between Seasons 4 and 5 - You've Got Chainmail",
                "Mailbag 8 - Between Young Old Derf Chronicals Episodes 2 and 3",
            },
            ["Live Shows"] = new[]
            {
                "L01  - Mid Season 1 - Bad Ombre FT. Jeff Hiller", "l02 - Between Seasons 1 and 2 - Shiftin the Night Away FT. Alison Decker",
                "L13 - After Season 5 - Past Times at Ranguu High FT. Ify Nwadiwe",
                "L14 - Just after Season 4 Episode 1 - What Goes Throup_ Must Come Clown FT. Justin Tyler",
            },
        };

        /// <summary>The routes Zyxx is given, in the order they are tried.</summary>
        internal static PodcastRoute[] ZyxxRoutes() => new[]
        {
            new PodcastRoute { Title = @"^D(\d+):\s*(.+)$", Folder = "The Young Old Derf Chronicals", Name = "D{1} {2}", KeepFeedTitle = true },
            new PodcastRoute { Title = @"^L(\d+):\s*(.+)$", Folder = "Live Shows", Name = "L{1} - {2}" },
            new PodcastRoute { Title = "mailbag", Folder = "Mailbag Episodes", Name = "Mailbag {number} - {title}" },
            new PodcastRoute { Type = "bonus", Description = @"legum|adventurer|\bdnd\b|d&d|dungeons|actual play|campaign", Folder = "Bonus Content", Name = "{number} - D&D Actual Play - {title}" },
            new PodcastRoute { Description = "maxfundrive|max fun drive", Folder = "Bonus Content", Name = "{number} - MaxFunDrive - {title}" },
            new PodcastRoute { Type = "bonus|trailer", Folder = "Bonus Content", Name = "{number} - {title}" },
            new PodcastRoute { Type = "full", Folder = "Mission to Zyxx" },
        };

        private static PodcastFeedEpisode Entry(string title, string type, string date, string notes)
        {
            return new PodcastFeedEpisode
            {
                Title = title,
                Guid = title,
                EnclosureUrl = "https://example.invalid/" + Uri.EscapeDataString(title) + ".mp3",
                EpisodeType = type,
                PublishedAt = DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal),
                Description = notes,
            };
        }

        private static List<PodcastFeedEpisode> TheTwelve() => new()
        {
            Entry("Larry and Booket Die", "bonus", "2026-09-03", "Welcome back, adventurers! We join our merry band in the midst of a great revelry. Samesies finds a muse, Dwaynne shows off his bicepticus, and new headaches come in tiny precocious packages."),
            Entry("Mider-Span: Can You Slay?", "bonus", "2026-08-05", "Just your friendly neighborhood Legumies, descending to the final level of this cursed cave, where they encounter a beast with darkness that's darker than anything you can imagine."),
            Entry("Ex and the Pity", "bonus", "2026-07-22", "And just like that, the Legumes are back for another adventure. Wait oh cruck, we forgot about Larry and Samesies!"),
            Entry("A Legumiful Mine", "bonus", "2026-07-08", "The Legumies’ cave adventure continues with headbutting, skeleton flirting and enough injuries to go around."),
            Entry("D06: The Morgue the Merrier", "full", "2026-06-24", "What happens when you die? Well, everyone else keeps living, unless they were sitting next to you on the rollercoaster that went off the track."),
            Entry("Hello From the Tragic Cavern", "bonus", "2026-06-11", "Our adventurers do the smartest thing and split up: Four (plus Squelch) into the unnaturally dark caves, two to confront Booket’s ex-lover."),
            Entry("The Scoldy Peaches", "bonus", "2026-05-27", "How many knaves can fit in a nave, you ask? Finally, an answer, as the Legumies continue their totally sensical DnD adventure."),
            Entry("D05: 50 First Deaths", "full", "2026-05-13", "Hold on to your zippers, space friends, because this is the installment you’ve been waiting for."),
            Entry("Strutting the Stuff", "bonus", "2026-04-29", "Alden and Seth are here to entertain you during the FINAL week of the MaxFunDrive. Hear about all the amazing STUFF you can get for supporting our show and MaxFun – including a brand new BONUS episode."),
            Entry("Dew or Dew Not, There Are No Dice", "bonus", "2026-04-22", "It's the MaxFunDrive! Please support us at https://maximumfun.org/joinzyxx In this installment of our DnD adventure, the changeling sorcerer Casseidi Mossborn dumps some serious lore on the Legumies."),
            Entry("Casters on Casters: Jeremy Bent and Austin Taylor", "bonus", "2026-04-20", "It's MaxFunDrive. And here, for the first time, we give you an exclusive look (well, listen) at the craft of podcasting: presenting Casters on Casters."),
            Entry("The Ballad of the Battle of the Band of the Bards", "bonus", "2026-04-09", "In the newest installment of our Legumies DnD adventure, we answer the question on everyone's* lips: What has Samesies been up to this whole time?"),
        };

        private static IReadOnlyCollection<string> StemsIn(string folder)
        {
            return _folders.TryGetValue(Path.GetFileName(folder), out var stems) ? stems : Array.Empty<string>();
        }

        [Fact]
        public void TheTwelveNewZyxxEpisodesAreFiledLikeTheirNeighbours()
        {
            var places = PodcastFiling.Place(ZyxxRoutes(), TheTwelve(), Zyxx, StemsIn);

            var filed = places.ToDictionary(
                pair => pair.Key.Title,
                pair => (Folder: Path.GetRelativePath(Zyxx, pair.Value.Folder), pair.Value.Stem, pair.Value.ShownName));

            Assert.Equal(12, filed.Count);
            Assert.Equal(("Bonus Content", "24 - D&D Actual Play - The Ballad of the Battle of the Band of the Bards", "24 - D&D Actual Play - The Ballad of the Battle of the Band of the Bards"), filed["The Ballad of the Battle of the Band of the Bards"]);
            Assert.Equal(("Bonus Content", "25 - MaxFunDrive - Casters on Casters - Jeremy Bent and Austin Taylor", "25 - MaxFunDrive - Casters on Casters: Jeremy Bent and Austin Taylor"), filed["Casters on Casters: Jeremy Bent and Austin Taylor"]);
            Assert.Equal(("Bonus Content", "26 - D&D Actual Play - Dew or Dew Not, There Are No Dice", "26 - D&D Actual Play - Dew or Dew Not, There Are No Dice"), filed["Dew or Dew Not, There Are No Dice"]);
            Assert.Equal(("Bonus Content", "27 - MaxFunDrive - Strutting the Stuff", "27 - MaxFunDrive - Strutting the Stuff"), filed["Strutting the Stuff"]);
            Assert.Equal(("The Young Old Derf Chronicals", "D05 50 First Deaths", (string?)null), filed["D05: 50 First Deaths"]);
            Assert.Equal("28 - D&D Actual Play - The Scoldy Peaches", filed["The Scoldy Peaches"].Stem);
            Assert.Equal("29 - D&D Actual Play - Hello From the Tragic Cavern", filed["Hello From the Tragic Cavern"].Stem);
            Assert.Equal(("The Young Old Derf Chronicals", "D06 The Morgue the Merrier", (string?)null), filed["D06: The Morgue the Merrier"]);
            Assert.Equal("30 - D&D Actual Play - A Legumiful Mine", filed["A Legumiful Mine"].Stem);
            Assert.Equal("31 - D&D Actual Play - Ex and the Pity", filed["Ex and the Pity"].Stem);
            Assert.Equal(("Bonus Content", "32 - D&D Actual Play - Mider-Span - Can You Slay", "32 - D&D Actual Play - Mider-Span: Can You Slay?"), filed["Mider-Span: Can You Slay?"]);
            Assert.Equal("33 - D&D Actual Play - Larry and Booket Die", filed["Larry and Booket Die"].Stem);
        }

        [Fact]
        public void TheOrderTheyArriveInDoesNotChangeTheirNumbers()
        {
            var forwards = PodcastFiling.Place(ZyxxRoutes(), TheTwelve(), Zyxx, StemsIn);
            var backwards = PodcastFiling.Place(ZyxxRoutes(), Enumerable.Reverse(TheTwelve()).ToList(), Zyxx, StemsIn);

            Assert.Equal(
                forwards.Select(pair => pair.Value.Stem).OrderBy(stem => stem, StringComparer.Ordinal),
                backwards.Select(pair => pair.Value.Stem).OrderBy(stem => stem, StringComparer.Ordinal));
        }

        [Fact]
        public void AMailbagTakesTheNextWholeNumber()
        {
            Assert.Equal((9, 1), PodcastFiling.FirstFree(_folders["Mailbag Episodes"], "Mailbag "));

            var places = PodcastFiling.Place(ZyxxRoutes(), new[] { Entry("Blast From The Past: Mailbag #3!", "bonus", "2026-02-25", "A mailbag from the vault.") }, Zyxx, StemsIn);

            var place = Assert.Single(places).Value;
            Assert.Equal("Mailbag Episodes", Path.GetFileName(place.Folder));
            Assert.Equal("Mailbag 9 - Blast From The Past - Mailbag #3!", place.Stem);
            Assert.Equal("Mailbag 9 - Blast From The Past: Mailbag #3!", place.ShownName);
        }

        [Fact]
        public void ALiveShowKeepsItsOwnNumber()
        {
            var places = PodcastFiling.Place(ZyxxRoutes(), new[] { Entry("L15: Space Jamz [LIVE ft. Someone]", "bonus", "2026-10-12", "Recorded live in NYC.") }, Zyxx, StemsIn);

            Assert.Equal("L15 - Space Jamz [LIVE ft. Someone]", Assert.Single(places).Value.Stem);
        }

        /// <summary>A new episode of the show itself goes to the show's own folder, named the way that folder's files are.</summary>
        [Fact]
        public void AFullEpisodeGoesToTheShowsOwnFolder()
        {
            var places = PodcastFiling.Place(ZyxxRoutes(), new[] { Entry("601: The Return", "full", "2026-11-01", "Our crew is back.") }, Zyxx, StemsIn);

            var place = Assert.Single(places).Value;
            Assert.Equal("Mission to Zyxx", Path.GetFileName(place.Folder));
            Assert.Null(place.Stem);
            Assert.Null(place.ShownName);
        }

        [Fact]
        public void AnEmptyFolderStartsAtOneTwoWide()
        {
            Assert.Equal((1, 2), PodcastFiling.FirstFree(Array.Empty<string>(), string.Empty));
        }

        [Fact]
        public void AnEntryNoRouteTakesGoesWhereItAlwaysWent()
        {
            var derfOnly = new[] { ZyxxRoutes()[0] };

            var places = PodcastFiling.Place(derfOnly, TheTwelve(), Zyxx, StemsIn);

            Assert.Equal(new[] { "D05: 50 First Deaths", "D06: The Morgue the Merrier" }, places.Keys.Select(entry => entry.Title).OrderBy(title => title, StringComparer.Ordinal));
        }

        [Fact]
        public void TheZyxxRoutesAreAllowed()
        {
            PodcastFiling.Validate(ZyxxRoutes());
        }

        [Theory]
        [InlineData("../Elsewhere")]
        [InlineData("/media/podcasts/Elsewhere")]
        [InlineData("")]
        [InlineData("Bonus Content/../../Elsewhere")]
        [InlineData("Bonus Content/./Live")]
        public void AFolderOutsideThePodcastIsRefused(string folder)
        {
            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Folder = folder } }));
        }

        [Theory]
        [InlineData("(", null, null, null)]
        [InlineData(null, "[", null, null)]
        [InlineData(null, null, "episode", null)]
        [InlineData(@"^D(\d+)$", null, null, "D{2}")]
        [InlineData(null, null, null, "{title} {number}")]
        [InlineData(null, null, null, "{year} - {title}")]
        [InlineData(null, null, null, "{number}: {title}")]
        public void ARouteThatCannotBeFollowedIsRefused(string? title, string? description, string? type, string? name)
        {
            var route = new PodcastRoute { Title = title, Description = description, Type = type, Folder = "Bonus Content", Name = name };

            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { route }));
        }

        /// <summary>The donor feed's routes: everything it brings is labelled as its.</summary>
        private static PodcastRoute[] DonorThenPublic() => new[]
        {
            new PodcastRoute
            {
                Feed = "Donor",
                Title = @"^(?:Mission to Zyxx - )?(.+?)(?:\s*\((?:post-)?MaxFunDrive \d{4}\))?(?:\s*\(December to Be Member \d{4} re-release\))?$",
                Folder = "Bonus Content",
                Name = "{number} - Donor Bonus - {1}",
            },
        }.Concat(ZyxxRoutes()).ToArray();

        [Fact]
        public void ARouteForAFeedTakesOnlyThatFeedsEntries()
        {
            var blurbs = Entry("Mission to Zyxx - Blurbs for Derf", "bonus", "2026-04-20", "Derf needs blurbs.");
            var scoldy = TheTwelve().Single(entry => entry.Title == "The Scoldy Peaches");
            string? Label(PodcastFeedEpisode entry) => ReferenceEquals(entry, blurbs) ? "donor" : "Public";

            var places = PodcastFiling.Place(DonorThenPublic(), new[] { blurbs, scoldy }, Zyxx, StemsIn, Label);

            // One folder, one count: the donor episode came out first and takes 24.
            Assert.Equal("24 - Donor Bonus - Blurbs for Derf", places[blurbs].Stem);
            Assert.Equal("25 - D&D Actual Play - The Scoldy Peaches", places[scoldy].Stem);
        }

        [Fact]
        public void AnEntryFromTheOnlyFeedIsNotTakenByARouteForANamedFeed()
        {
            var blurbs = Entry("Mission to Zyxx - Blurbs for Derf", "bonus", "2026-04-20", "Derf needs blurbs.");

            var (route, _) = PodcastFiling.FirstMatch(DonorThenPublic(), blurbs);

            Assert.Null(route!.Feed);
        }

        [Fact]
        public void AnEntryAskedForGoesWhereItWasAskedToGo()
        {
            var paradox = Entry("The Paradox", "bonus", "2025-03-26", "It's a paradox.");
            var placements = new Dictionary<string, PodcastWantedEntry>
            {
                ["The Paradox"] = new PodcastWantedEntry { Id = "The Paradox", Folder = "Bonus Content", Name = "14.5 - Hiatus - The Paradox" },
            };

            var places = PodcastFiling.Place(ZyxxRoutes(), new[] { paradox }, Zyxx, StemsIn, null, placements);

            Assert.Equal(Path.Combine(Zyxx, "Bonus Content"), places[paradox].Folder);
            Assert.Equal("14.5 - Hiatus - The Paradox", places[paradox].Stem);
            Assert.Equal("14.5 - Hiatus - The Paradox", places[paradox].ShownName);
        }

        [Fact]
        public void ANameAskedForKeepsItsPunctuationOnScreenAndLosesItInTheFileName()
        {
            var trailer = Entry("Season 3 Coming March 20th... on Maximum Fun!", "trailer", "2019-02-06", "Season 3.");
            var placements = new Dictionary<string, PodcastWantedEntry>
            {
                [trailer.Guid!] = new PodcastWantedEntry { Id = trailer.Guid, Folder = "Mission to Zyxx", Name = "300 Season 3: Coming March 20th" },
            };

            var places = PodcastFiling.Place(Array.Empty<PodcastRoute>(), new[] { trailer }, Zyxx, StemsIn, null, placements);

            Assert.Equal("300 Season 3 - Coming March 20th", places[trailer].Stem);
            Assert.Equal("300 Season 3: Coming March 20th", places[trailer].ShownName);
        }

        [Fact]
        public void AFolderAloneLeavesTheNameToTheFolder()
        {
            var trailer = Entry("Season 2 Trailer", "trailer", "2018-05-13", "Season 2.");
            var placements = new Dictionary<string, PodcastWantedEntry> { [trailer.Guid!] = new PodcastWantedEntry { Id = trailer.Guid, Folder = "Mission to Zyxx" } };

            var places = PodcastFiling.Place(ZyxxRoutes(), new[] { trailer }, Zyxx, StemsIn, null, placements);

            Assert.Equal(Path.Combine(Zyxx, "Mission to Zyxx"), places[trailer].Folder);
            Assert.Null(places[trailer].Stem);
        }

        /// <summary>One household's rule for Zyxx: no trailers, no announcements.</summary>
        private static PodcastRoute[] NoTrailersThenZyxx() => new[]
        {
            new PodcastRoute { Type = "trailer", Skip = true },
            new PodcastRoute { Title = @"\bannounc", Skip = true },
        }.Concat(ZyxxRoutes()).ToArray();

        [Fact]
        public void ASkippingRouteKeepsItsEntriesOutAndPlacesNothing()
        {
            var trailer = Entry("Season 5 Trailer and Announcement!", "trailer", "2021-04-14", "Season 5.");
            var stuff = Entry("Announcement: stuff Stuff STUFF!", "bonus", "2020-07-30", "Stuff you can get.");
            var scoldy = TheTwelve().Single(entry => entry.Title == "The Scoldy Peaches");

            var excluded = PodcastFiling.Excluded(NoTrailersThenZyxx(), new[] { trailer, stuff, scoldy });
            var places = PodcastFiling.Place(NoTrailersThenZyxx(), new[] { trailer, stuff, scoldy }, Zyxx, StemsIn);

            Assert.Equal(new[] { trailer, stuff }, excluded);
            Assert.Equal(new[] { scoldy }, places.Keys);
            Assert.Equal("24 - D&D Actual Play - The Scoldy Peaches", places[scoldy].Stem);
        }

        [Fact]
        public void WithoutASkippingRouteNothingIsKeptOut()
        {
            Assert.Empty(PodcastFiling.Excluded(ZyxxRoutes(), TheTwelve()));
        }

        [Fact]
        public void ASkippingRouteIsAllowedWithoutAFolderAndRefusedWithOne()
        {
            PodcastFiling.Validate(NoTrailersThenZyxx());
            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Type = "trailer", Skip = true, Folder = "Bonus Content" } }));
            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Type = "trailer", Skip = true, Name = "{title}" } }));
            Assert.Throws<ArgumentException>(() => PodcastFiling.Validate(new[] { new PodcastRoute { Skip = true } }));
        }

        [Fact]
        public void ARouteNamingAFeedNoFeedIsLabelledIsRefused()
        {
            Assert.Throws<ArgumentException>(() => PodcastFiling.ValidateFeeds(DonorThenPublic(), new[] { "Public" }));
            PodcastFiling.ValidateFeeds(DonorThenPublic(), new[] { "Public", "DONOR" });
        }

        [Theory]
        [InlineData(null, "Bonus Content", "x")]
        [InlineData("g1", "../Elsewhere", "x")]
        [InlineData("g1", "Bonus Content", "???")]
        [InlineData("g1", "Bonus Content", "   ")]
        public void APlaceThatCannotBeUsedIsRefused(string? id, string? folder, string? name)
        {
            Assert.Throws<ArgumentException>(() => PodcastFiling.ValidatePlacement(new PodcastWantedEntry { Id = id, Folder = folder, Name = name }));
        }
    }
}

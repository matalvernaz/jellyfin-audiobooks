using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A new file is named the way its folder already names files.
    /// </summary>
    public class PodcastFileNamesTests
    {
        /// <summary>A name another entry's file already has is not reused: the date tells them apart, then a number.</summary>
        [Fact]
        public void ANameAnotherEntryHasIsMadeDistinct()
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Trailer", "Trailer (2026-09-01)" };
            var day = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

            Assert.Equal("Fresh.mp3", PodcastFileNames.Distinct("Fresh.mp3", taken, day));
            Assert.Equal("Trailer (2026-09-08).mp3", PodcastFileNames.Distinct("Trailer.mp3", taken, day.AddDays(7)));
            Assert.Equal("Trailer (2).mp3", PodcastFileNames.Distinct("Trailer.mp3", taken, day));
            Assert.Equal("Trailer (2).mp3", PodcastFileNames.Distinct("Trailer.mp3", taken, null));
            Assert.Equal("trailer (2).m4a", PodcastFileNames.Distinct("trailer.m4a", taken, null));
            Assert.Equal(
                "2026-09-01 - Trailer (2).mp3",
                PodcastFileNames.Distinct("2026-09-01 - Trailer.mp3", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2026-09-01 - Trailer" }, day));
        }

        [Fact]
        public void AFolderOfDashedNamesIsHyphenated()
        {
            var stems = new[]
            {
                "Alone-in-the-Dark", "SCP-3627-“Dreamy-Jasters”", "Class-of-'76-Part-Eight", "What-is-SCP", "April-1"
            };

            Assert.Equal(PodcastFileNameStyle.Hyphenated, PodcastFileNames.Detect(stems));
        }

        [Fact]
        public void AFolderOfDatedNamesIsDated()
        {
            var stems = new[]
            {
                "2026-07-02 - A Dream Come True", "2026-06-25 - The 80's Cycle", "2026-06-18 - Orcadian Horsemen", "Trailer"
            };

            Assert.Equal(PodcastFileNameStyle.Dated, PodcastFileNames.Detect(stems));
        }

        [Fact]
        public void AFolderOfOrdinaryNamesIsPlain()
        {
            var stems = new[]
            {
                "MAG 100 - I Guess You Had To Be There", "Announcement： 2023 Holiday News from Rusty Towers",
                "What The Ghost？ - Highgate Cemetery", "Lovecraftesque - Part 1"
            };

            Assert.Equal(PodcastFileNameStyle.Plain, PodcastFileNames.Detect(stems));
        }

        /// <summary>Titles from six of one library's folders, and the names those folders hold for them.</summary>
        [Theory]
        [InlineData("Chapter 42: Speedrun!", "Chapter 42_ Speedrun")]
        [InlineData("503 — Our Lost Time: Everywhere Anytime", "503 _ Our Lost Time_ Everywhere Anytime")]
        [InlineData("S3 07 | Everybody loves Darren", "S3 07 _ Everybody loves Darren")]
        [InlineData("S3 08 | Warning: Gayle’s punch", "S3 08 _ Warning_ Gayle_s punch")]
        [InlineData("Entry #212: “Dream”", "Entry _212_ _Dream")]
        [InlineData("Episode 1.1 | What is fixed to the soil...", "Episode 1.1 _ What is fixed to the soil")]
        [InlineData("Season 4 Episode 9: The Last Nail in the Coffin", "Season 4 Episode 9_ The Last Nail in the Coffin")]
        [InlineData("Chapter 20D Interlude: 04: The Dead Woman of Brownie's Creek", "Chapter 20D Interlude_ 04_ The Dead Woman of Brownie's Creek")]
        [InlineData("2.6 Umbra (part one)", "2.6 Umbra (part one)")]
        [InlineData("The Midnight Burger ÜberBlooper Reel!", "The Midnight Burger ÜberBlooper Reel")]
        public void UnderscoredNamesMatchTheFolder(string title, string stem)
        {
            Assert.Equal(stem, PodcastFileNames.Underscore(title));
            Assert.Equal(stem + ".mp3", PodcastFileNames.Name(PodcastFileNameStyle.Underscored, title, null, ".mp3"));
        }

        [Fact]
        public void AFolderIsTheSchemeItsOwnMatchedFilesFollow()
        {
            var underscored = new[]
            {
                ("Chapter 42: Speedrun!", "Chapter 42_ Speedrun"),
                ("Chapter 43: Adventure", "Chapter 43_ Adventure"),
                ("Welcome to the Horizon Part 10: Phoenix", "Welcome to the Horizon Part 10_ Phoenix"),
                ("Omega Station", "Omega Station"),
            };
            var plain = new[]
            {
                ("Announcement: 2023 Holiday News from Rusty Towers", "Announcement： 2023 Holiday News from Rusty Towers"),
                ("What The Ghost? - Highgate Cemetery", "What The Ghost？ - Highgate Cemetery"),
                ("MAG - Goodbye for Now", "MAG - Goodbye for Now"),
            };
            var hyphenated = new[]
            {
                ("SCP-2519: \"Cry Me A River\"", "SCP-2519-Cry-Me-A-River"),
                ("An Important Update", "An-Important-Update"),
                ("SCP-8105: \"105.7 Easy FM\"", "SCP-8105-105-7-Easy-FM"),
            };

            Assert.Equal(PodcastFileNameStyle.Underscored, PodcastFileNames.Detect(underscored.Select(p => p.Item2).ToList(), underscored));
            Assert.Equal(PodcastFileNameStyle.Plain, PodcastFileNames.Detect(plain.Select(p => p.Item2).ToList(), plain));
            Assert.Equal(PodcastFileNameStyle.Hyphenated, PodcastFileNames.Detect(hyphenated.Select(p => p.Item2).ToList(), hyphenated));
        }

        /// <summary>Titles with nothing to tell the schemes apart leave the plain name, which is what the folder already looks like.</summary>
        [Fact]
        public void TitlesThatCannotTellTheSchemesApartGiveThePlainName()
        {
            var pairs = new[] { ("1.1 Incoming", "1.1 Incoming"), ("2.6 Umbra (part one)", "2.6 Umbra (part one)"), ("Revolutions in the Air", "Revolutions in the Air") };

            Assert.Equal(PodcastFileNameStyle.Plain, PodcastFileNames.Detect(pairs.Select(p => p.Item2).ToList(), pairs));
        }

        [Fact]
        public void WithNothingMatchedUnderscoresInTheNamesDecide()
        {
            var stems = new[] { "Chapter 01_ The Transdimensional Haboob", "Chapter 02_ Planet Straightforward", "Young Leif Part 9_ Exit Interview", "Omega Station" };

            Assert.Equal(PodcastFileNameStyle.Underscored, PodcastFileNames.Detect(stems, Array.Empty<(string, string)>()));
        }

        [Fact]
        public void ADatedFolderStaysDatedWhateverItsFilesMatch()
        {
            var pairs = new[] { ("A Hottie in the Cold", "2021-11-08 - A Hottie in the Cold"), ("Rated M For Movie", "2021-11-22 - Rated M For Movie"), ("Neil's Reel", "2023-10-09 - Neil's Reel") };

            Assert.Equal(PodcastFileNameStyle.Dated, PodcastFileNames.Detect(pairs.Select(p => p.Item2).ToList(), pairs));
        }

        [Fact]
        public void TooFewFilesToHaveASchemeGetDates()
        {
            Assert.Equal(PodcastFileNameStyle.Dated, PodcastFileNames.Detect(Array.Empty<string>()));
            Assert.Equal(PodcastFileNameStyle.Dated, PodcastFileNames.Detect(new[] { "One-Off", "Another-One" }));
        }

        /// <summary>Titles from one folder's feed, and the names the folder already holds for them.</summary>
        [Theory]
        [InlineData("Situationally Comedic Persons #10: Special Announcement", "Situationally-Comedic-Persons-10-Special-Announcement")]
        [InlineData("Situationally Comedic Persons #9: So, Come Here Often?", "Situationally-Comedic-Persons-9-So,-Come-Here-Often")]
        [InlineData("Presenting: Something's Amiss at Juniper's House", "Presenting-Something's-Amiss-at-Juniper's-House")]
        [InlineData("SCP-7376: “Cain and Abel- Part 2: Cain”", "SCP-7376-“Cain-and-Abel-Part-2-Cain”")]
        [InlineData("SCP-3840: “We Stand On Guard For Thee.”", "SCP-3840-“We-Stand-On-Guard-For-Thee-”")]
        [InlineData("SCP-835: \"Expunged Data Released\"", "SCP-835-Expunged-Data-Released")]
        [InlineData("SCP-173: The Statue. The Original.", "SCP-173-The-Statue-The-Original")]
        [InlineData("Creator Chat w/ Pacific & Eleanor Hyde - World Gone Wrong", "Creator-Chat-w-Pacific-Eleanor-Hyde-World-Gone-Wrong")]
        [InlineData("SCP-2521: \"##-#####-##-#\"", "SCP-2521")]
        [InlineData("SCP_2744//TATTLETALE_", "SCP-2744-TATTLETALE")]
        [InlineData("Serapis Pt. 12 - 1921", "Serapis-Pt-12-1921")]
        [InlineData("SCP-2951: \"10,000 Years\"", "SCP-2951-10,000-Years")]
        [InlineData("SCP-8081: “The 80’s Cycle”", "SCP-8081-“The-80’s-Cycle”")]
        public void HyphenatedNamesMatchTheFolder(string title, string stem)
        {
            Assert.Equal(stem + ".mp3", PodcastFileNames.Name(PodcastFileNameStyle.Hyphenated, title, null, ".mp3"));
        }

        [Theory]
        [InlineData("Announcement: 2023 Holiday News from Rusty Towers", "Announcement： 2023 Holiday News from Rusty Towers")]
        [InlineData("What The Ghost? - Highgate Cemetery", "What The Ghost？ - Highgate Cemetery")]
        [InlineData("Episode 1.1 | What is fixed to the soil", "Episode 1.1 ｜ What is fixed to the soil")]
        [InlineData("  Two   spaces  ", "Two spaces")]
        [InlineData("...leading dots and trailing.", "leading dots and trailing")]
        [InlineData("A/B \\ C * D \" E < F > G", "A⧸B ⧹ C ＊ D ＂ E ＜ F ＞ G")]
        public void PlainNamesKeepTheTitleWithFullWidthPunctuation(string title, string stem)
        {
            Assert.Equal(stem + ".m4a", PodcastFileNames.Name(PodcastFileNameStyle.Plain, title, null, "m4a"));
        }

        [Fact]
        public void DatedNamesPutTheDayFirst()
        {
            var when = new DateTime(2026, 7, 2, 15, 30, 0, DateTimeKind.Utc);

            Assert.Equal(
                "2026-07-02 - SCP-4004： “A Dream Come True”.mp3",
                PodcastFileNames.Name(PodcastFileNameStyle.Dated, "SCP-4004: “A Dream Come True”", when, ".mp3"));
        }

        [Fact]
        public void AnUndatedEntryInADatedFolderIsPlain()
        {
            Assert.Equal("Trailer.mp3", PodcastFileNames.Name(PodcastFileNameStyle.Dated, "Trailer", null, ".mp3"));
        }

        [Fact]
        public void NoTitleStillNamesTheFile()
        {
            var when = new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc);

            Assert.Equal("2026-07-02.mp3", PodcastFileNames.Name(PodcastFileNameStyle.Hyphenated, string.Empty, when, ".mp3"));
            Assert.Equal("Episode.mp3", PodcastFileNames.Name(PodcastFileNameStyle.Plain, null, null, ".mp3"));
        }

        [Fact]
        public void AStemIsCutToFitAFileSystem()
        {
            var name = PodcastFileNames.Name(PodcastFileNameStyle.Plain, new string('é', 300), null, ".mp3");

            Assert.True(System.Text.Encoding.UTF8.GetByteCount(name) <= 255);
            Assert.EndsWith(".mp3", name, StringComparison.Ordinal);
        }

        /// <summary>
        /// A show's folder is cut as an episode's file is: a show named with a paragraph, or a feed with a very long
        /// title, must still get a folder the disk takes, and a short name is left as it is.
        /// </summary>
        [Fact]
        public void AFolderNameIsCutToFitAFileSystem()
        {
            var paragraph = string.Join(' ', Enumerable.Repeat("Witness History takes you inside big moments from the past.", 10));

            var folder = PodcastFileNames.Folder(paragraph);

            Assert.True(System.Text.Encoding.UTF8.GetByteCount(folder) <= 200);
            Assert.StartsWith(folder, paragraph, StringComparison.Ordinal);
            Assert.False(folder.EndsWith(' ', StringComparison.Ordinal) || folder.EndsWith('.', StringComparison.Ordinal));
            Assert.Equal(new string('é', 100), PodcastFileNames.Folder(new string('é', 150)));
            Assert.Equal("Mission to Zyxx", PodcastFileNames.Folder("  Mission to Zyxx. "));
            Assert.Equal(string.Empty, PodcastFileNames.Folder(null));
        }

        [Theory]
        [InlineData("https://example.invalid/episodes/100.mp3?aid=rss", null, ".mp3")]
        [InlineData("https://example.invalid/episodes/100.M4A", null, ".m4a")]
        [InlineData("https://example.invalid/download/audio", "audio/mp4", ".m4a")]
        [InlineData("https://example.invalid/download/audio", "audio/ogg; codecs=opus", ".ogg")]
        [InlineData("https://example.invalid/download/audio", "application/octet-stream", ".mp3")]
        [InlineData(null, null, ".mp3")]
        [InlineData("https://example.invalid/a.tar.gz.backup", null, ".mp3")]
        public void TheExtensionComesFromTheAddressThenTheType(string? url, string? contentType, string expected)
        {
            Assert.Equal(expected, PodcastFileNames.ExtensionFor(url, contentType));
        }

        [Theory]
        [InlineData("mp3", ".mp3")]
        [InlineData(".OGG", ".ogg")]
        [InlineData("", ".mp3")]
        [InlineData(null, ".mp3")]
        [InlineData(".toolongext", ".mp3")]
        public void AnExtensionIsNormalised(string? extension, string expected)
        {
            Assert.EndsWith(expected, PodcastFileNames.Name(PodcastFileNameStyle.Plain, "Title", null, extension), StringComparison.Ordinal);
        }

        /// <summary>A title written into a folder somebody named by hand: what a file name cannot hold is reworded or left out.</summary>
        [Theory]
        [InlineData("Mider-Span: Can You Slay?", "Mider-Span - Can You Slay")]
        [InlineData("Casters on Casters: Jeremy Bent and Austin Taylor", "Casters on Casters - Jeremy Bent and Austin Taylor")]
        [InlineData("AC/DC \"Live\" *now* <here> | there", "AC-DC 'Live' now here there")]
        [InlineData("  ...Trailing dots...  ", "Trailing dots")]
        [InlineData("Dew or Dew Not, There Are No Dice", "Dew or Dew Not, There Are No Dice")]
        public void TidyRewordsWhatAFileNameCannotHold(string title, string expected)
        {
            Assert.Equal(expected, PodcastFileNames.Tidy(title));
        }

        [Fact]
        public void ExactKeepsTheNameAndAddsTheExtension()
        {
            Assert.Equal("24 - D&D Actual Play - Title.mp3", PodcastFileNames.Exact("24 - D&D Actual Play - Title", "mp3"));
        }
    }
}

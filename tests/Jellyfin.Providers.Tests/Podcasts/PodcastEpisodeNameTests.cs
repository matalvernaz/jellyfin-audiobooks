using System;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What file names from a real podcast library say about their episodes' order.
    /// </summary>
    public class PodcastEpisodeNameTests
    {
        [Theory]
        [InlineData("S1 E1 _ With me, even when you_re not", 1, 1, "With me, even when you_re not")]
        [InlineData("S3 08 _ Warning_ Gayle_s punch", 3, 8, "Warning_ Gayle_s punch")]
        [InlineData("S1E03 Locked in", 1, 3, "Locked in")]
        [InlineData("Season 4 Episode 9_ The Last Nail in the Coffin", 4, 9, "The Last Nail in the Coffin")]
        [InlineData("Series 2 - Episode 4 - Different back then", 2, 4, "Different back then")]
        [InlineData("Episode 1.3 _ Trash Talking", 1, 3, "Trash Talking")]
        [InlineData("1.3 Revolutions in the Air", 1, 3, "Revolutions in the Air")]
        [InlineData("103 _ Airlocked", 1, 3, "Airlocked")]
        [InlineData("101 _ Welcome to EOS10", 1, 1, "Welcome to EOS10")]
        [InlineData("Chapter 01_ The Transdimensional Haboob", null, 1, "The Transdimensional Haboob")]
        [InlineData("Entry _000_ _Ritual", null, 0, "Ritual")]
        [InlineData("Episode 12", null, 12, "Episode 12")]
        [InlineData("001 Whit's Flop", null, 1, "Whit's Flop")]
        [InlineData("876 Page from the Playbook", null, 876, "Page from the Playbook")]
        [InlineData("01 - SP-Death", null, 1, "SP-Death")]
        [InlineData("20 - Neil's Reel", null, 20, "Neil's Reel")]
        [InlineData("03 Supposition - Tin Can", null, 3, "Supposition - Tin Can")]
        [InlineData("1. Incoming", null, 1, "Incoming")]
        [InlineData("MAG 100 - I Guess You Had To Be There", null, 100, "I Guess You Had To Be There")]
        [InlineData("MAG 200 – Last Words", null, 200, "Last Words")]
        public void NumberingAtTheFrontIsRead(string name, int? season, int? episode, string title)
        {
            var numbering = PodcastEpisodeName.Parse(name);

            Assert.Equal(season, numbering.Season);
            Assert.Equal(episode, numbering.Episode);
            Assert.Equal(title, numbering.Title);
            Assert.Null(numbering.Date);
        }

        [Theory]
        [InlineData("12 Days of Christmas")]
        [InlineData("7 Habits of Highly Effective Anomalies")]
        [InlineData("2852-3004-Cousin-Johnny-and-the-Cicada")]
        [InlineData("3935-The-Thing-A-Quiet-Madness-Made")]
        [InlineData("SCP-049-The-Plague-Doctor")]
        [InlineData("SCP-4004-ADreamComeTrue")]
        [InlineData("Building the Panopticon - Making MAG 158 ")]
        [InlineData("Young Leif Part 9_ Exit Interview")]
        [InlineData("Announcement： 2023 Holiday News from Rusty Towers")]
        [InlineData("Season 1.5 Piffling Lives 3_ Random Mouse")]
        [InlineData("Season 2 Trailer")]
        [InlineData("A message from Turnbull and Webb, your friendly local mercenaries")]
        public void ATitleThatMerelyContainsANumberIsLeftAlone(string name)
        {
            var numbering = PodcastEpisodeName.Parse(name);

            Assert.False(numbering.HasAny);
            Assert.Equal(name.Trim(), numbering.Title);
        }

        [Fact]
        public void ADateFirstIsTheDate()
        {
            var numbering = PodcastEpisodeName.Parse("2026-07-02 - SCP-4004： “A Dream Come True”");

            Assert.Equal(new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc), numbering.Date);
            Assert.Null(numbering.Episode);
            Assert.Equal("SCP-4004： “A Dream Come True”", numbering.Title);
        }

        [Fact]
        public void ADateThenANumberGivesBoth()
        {
            var numbering = PodcastEpisodeName.Parse("2026-10-03 - MAG 201 - The New Archivist");

            Assert.Equal(new DateTime(2026, 10, 3, 0, 0, 0, DateTimeKind.Utc), numbering.Date);
            Assert.Equal(201, numbering.Episode);
            Assert.Equal("The New Archivist", numbering.Title);
        }

        [Theory]
        [InlineData("2026-13-40 - Nonsense")]
        [InlineData("0001-01-01 - Too Early")]
        public void AnImpossibleDateIsNotOne(string name)
        {
            Assert.Null(PodcastEpisodeName.Parse(name).Date);
        }

        [Theory]
        [InlineData("", "")]
        [InlineData("   ", "")]
        [InlineData(null, "")]
        public void NothingIsNothing(string? name, string title)
        {
            var numbering = PodcastEpisodeName.Parse(name);

            Assert.False(numbering.HasAny);
            Assert.Equal(title, numbering.Title);
        }

        [Theory]
        [InlineData("Album 67 - More than Meets the Eye", 67)]
        [InlineData("Season 2", 2)]
        [InlineData("Series 3", 3)]
        [InlineData("S1", 1)]
        [InlineData("Vol. 4", 4)]
        [InlineData("Bonus Content", null)]
        [InlineData("Ringtone Pack Vol. 1", null)]
        [InlineData("SCP Archives", null)]
        [InlineData("Unreleased Episodes", null)]
        [InlineData(null, null)]
        public void AFolderMayNameTheSeason(string? folder, int? season)
        {
            Assert.Equal(season, PodcastEpisodeName.SeasonOfFolder(folder));
        }

        [Fact]
        public void TheFolderFillsInTheSeasonTheFileNameLacks()
        {
            var numbering = PodcastEpisodeName.ParseFile(
                "/media/podcasts/Adventures in Odyssey/Album 01 - The Adventure Begins/001 Whit's Flop.mp3",
                "Album 01 - The Adventure Begins");

            Assert.Equal(1, numbering.Season);
            Assert.Equal(1, numbering.Episode);
            Assert.Equal("Whit's Flop", numbering.Title);
        }

        [Fact]
        public void TheFileNameOutranksTheFolderForTheSeason()
        {
            var numbering = PodcastEpisodeName.ParseFile("/media/podcasts/Show/Season 2/S3 E1 _ Misfiled.mp3", "Season 2");

            Assert.Equal(3, numbering.Season);
            Assert.Equal(1, numbering.Episode);
        }

        [Fact]
        public void AFlatPodcastHasNoFolderSeason()
        {
            var numbering = PodcastEpisodeName.ParseFile("/media/podcasts/Eos 10/103 _ Airlocked.mp3", null);

            Assert.Equal(1, numbering.Season);
            Assert.Equal(3, numbering.Episode);
        }

        /// <summary>The tag that repeats the show's name on every file is not a title.</summary>
        [Theory]
        [InlineData("The Fitzroy Diaries", "The Fitzroy Diaries", "Series 1", "/p/The Fitzroy Diaries/S1 E1 _ With me.mp3", "S1 E1 _ With me")]
        [InlineData("the fitzroy diaries!", "The Fitzroy Diaries", null, "/p/The Fitzroy Diaries/S1 E2 _ Different.mp3", "S1 E2 _ Different")]
        [InlineData("Tin Can", "Tin Can", "Tin Can", "/p/Tin Can/03 Supposition - Tin Can.mp3", "03 Supposition - Tin Can")]
        [InlineData("Airlocked", "EOS 10", null, "/p/Eos 10/103 _ Airlocked.mp3", "Airlocked")]
        [InlineData("  Into The Spider-Curse ", "The Magnus Archives", "The Magnus Archives", "/p/The Magnus Archives/x.mp3", "Into The Spider-Curse")]
        [InlineData(null, "Dear Bastard", null, "/p/Dear Bastard/Episode 1.3 _ Trash Talking.m4a", "Episode 1.3 _ Trash Talking")]
        [InlineData("", "Dear Bastard", null, "/p/Dear Bastard/Episode 1.3 _ Trash Talking.m4a", "Episode 1.3 _ Trash Talking")]
        public void TheTitleIsTheTagUnlessTheTagIsTheShow(string? tagged, string podcast, string? album, string path, string expected)
        {
            Assert.Equal(expected, PodcastEpisodeName.ChooseTitle(tagged, podcast, album, path));
        }

        /// <summary>
        /// A tag cut off at the old format's thirty characters gives way to the file's name, which runs on past it.
        /// A tag at the limit that the file does not continue, or one well short of the limit, is the title.
        /// </summary>
        [Theory]
        [InlineData("AIO005 - Gifts for Madge and", "/p/Adventures in Odyssey/Album 01 - The Adventure Begins/005 Gifts for Madge and Guy.mp3", "005 Gifts for Madge and Guy")]
        [InlineData("Mission to Zyxx L10 Live at th", "/p/Mission to Zyxx/Live Shows/L10 - Between Seasons 3 and 4 - Just the Tubes of Us FT. Rachel Wenitsky.mp3", "Mission to Zyxx L10 Live at th")]
        [InlineData("Gifts for Madge and", "/p/Adventures in Odyssey/Album 01 - The Adventure Begins/005 Gifts for Madge and Guy.mp3", "Gifts for Madge and")]
        [InlineData("10 Walter's Flying Bus - Score", "/p/Adventures in Odyssey/OAC Soundtracks/Season 01/10 Walter's Flying Bus - Score.mp3", "10 Walter's Flying Bus - Score")]
        public void ATitleCutAtTheOldLimitGivesWayToTheFileName(string tagged, string path, string expected)
        {
            Assert.Equal(expected, PodcastEpisodeName.ChooseTitle(tagged, "Adventures in Odyssey", null, path));
        }
    }
}

using MediaBrowser.Providers.MediaInfo;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo
{
    /// <summary>Tests audiobook series-tag interpretation.</summary>
    public class AudioBookTagParserTests
    {
        [Fact]
        public void ExplicitSeriesTagsWin()
        {
            var series = AudioBookTagParser.ParseSeries(
                "The Dresden Files", "10", "Dresden Files 1");

            Assert.Equal("The Dresden Files", series.Name);
            Assert.Equal(10, series.Index);
        }

        [Theory]
        [InlineData("Dresden Files 10", "Dresden Files", 10)]
        [InlineData("The Expanse Book 3", "The Expanse", 3)]
        public void GroupingCarryingAPositionIsAFallbackSeries(
            string grouping,
            string expectedName,
            int? expectedIndex)
        {
            var series = AudioBookTagParser.ParseSeries(null, null, grouping);

            Assert.Equal(expectedName, series.Name);
            Assert.Equal(expectedIndex, series.Index);
        }

        /// <summary>
        /// A grouping with no position in it names a franchise, not a reading
        /// order. "Mageborn Universe" spans four separate series, and adopting it
        /// filed two books of one trilogy under a series that does not exist
        /// while the third sat correctly under the real one.
        /// </summary>
        /// <summary>
        /// A grouping that is only a position word and a number names no
        /// series. "Book" was refused already; "Part", "Volume" and "Vol" each
        /// made a series of that name, which every book tagged that way joined.
        /// </summary>
        [Theory]
        [InlineData("Book 3")]
        [InlineData("Part 2")]
        [InlineData("Volume 4")]
        [InlineData("Vol 1")]
        [InlineData("Vol. 5")]
        public void ABarePositionIsNotASeriesName(string grouping)
        {
            var series = AudioBookTagParser.ParseSeries(null, null, grouping);

            Assert.Null(series.Name);
        }

        /// <summary>
        /// The same words with an explicit part number, where the fall-through
        /// branch would otherwise take the grouping as the series.
        /// </summary>
        [Theory]
        [InlineData("Part")]
        [InlineData("Volume")]
        public void APositionWordWithAnExplicitPartIsStillNotASeries(string grouping)
        {
            var series = AudioBookTagParser.ParseSeries(null, "2", grouping);

            Assert.Null(series.Name);
            Assert.Equal(2, series.Index);
        }

        [Theory]
        [InlineData("Mageborn Universe")]
        [InlineData("Discworld")]
        [InlineData("The Dark Is Rising Sequence #1")]
        public void PositionLessGroupingIsNotASeries(string grouping)
        {
            var series = AudioBookTagParser.ParseSeries(null, null, grouping);

            Assert.Null(series.Name);
            Assert.Null(series.Index);
        }

        /// <summary>
        /// An explicit part number is the evidence the grouping beside it is a
        /// reading order after all, so that pair is still trusted.
        /// </summary>
        [Fact]
        public void PositionLessGroupingIsKeptWhenAnExplicitPartNamesThePosition()
        {
            var series = AudioBookTagParser.ParseSeries(null, "3", "Mageborn Universe");

            Assert.Equal("Mageborn Universe", series.Name);
            Assert.Equal(3, series.Index);
        }

        [Theory]
        [InlineData("0.5")]
        [InlineData("1-4")]
        public void FractionalAndRangedPositionsAreNotInvented(string position)
        {
            var series = AudioBookTagParser.ParseSeries("A Series", position, null);

            Assert.Null(series.Index);
        }

        /// <summary>
        /// Death Has Joined the Party's artist tag. It became one author called
        /// "Rachel Aaron, Travis Bach" (2026-09-24).
        /// </summary>
        [Theory]
        [InlineData("Rachel Aaron, Travis Bach", new[] { "Rachel Aaron", "Travis Bach" })]
        [InlineData("Temple Grandin Ph.D., Veronica Zysk, Sean Barron", new[] { "Temple Grandin Ph.D.", "Veronica Zysk", "Sean Barron" })]
        [InlineData("Jess Trepanier; Daryl Mayfield", new[] { "Jess Trepanier", "Daryl Mayfield" })]
        [InlineData("  Nicholas Cain  ", new[] { "Nicholas Cain" })]
        public void APackedTagNamesEachPerson(string value, string[] expected)
        {
            Assert.Equal(expected, AudioBookTagParser.SplitNames(value));
        }

        /// <summary>
        /// A comma inside one name. Splitting any of these makes two people out of
        /// one, which is worse than the packing it would undo.
        /// </summary>
        [Theory]
        [InlineData("Graphic Audio, LLC")]
        [InlineData("Goodkind, Terry")]
        [InlineData("Le Guin, Ursula K.")]
        [InlineData("Tolkien, J. R. R.")]
        [InlineData("TheFirstDefier, JF Brink")]
        public void ACommaInsideOneNameIsLeftAlone(string value)
        {
            Assert.Equal(new[] { value }, AudioBookTagParser.SplitNames(value));
        }

        /// <summary>
        /// A ripped book's title tag names the file. The book's name is in the
        /// album tag, so that is what the book is called. Every shape here was
        /// read from the live library on 2026-09-28.
        /// </summary>
        [Theory]
        [InlineData("Part 01", "Jackknife", "/graphic/Jackknife/JACKKNIFE1P01.mp3", "Jackknife")]
        [InlineData("STORMLIGHT0301P01", "The Stormlight Archive 3: Oathbringer (1 of 6)", "/graphic/Stormlight Archive/3 Oathbringer/1 of 6/STORMLIGHT0301P01.mp3", "The Stormlight Archive 3: Oathbringer (1 of 6)")]
        [InlineData("Track 1", "Rogue Angel 7: God of Thunder Disc 1", "/graphic/rogue angel/Rogue Angel 07 - God of Thunder/Rogue Angel 7- God of Thunder Disc 1/01 Track 1.mp3", "Rogue Angel 7: God of Thunder Disc 1")]
        [InlineData("ITRAVELBYNIGHT", "I Travel By Night", "/graphic/I Travel By Night/ITRAVELBYNIGHT.mp3", "I Travel By Night")]
        [InlineData("NB00", "Nuclear Bombshell 0: The Peach Blond Bomber", "/graphic/Nuclear Bombshell/0 the peach blond bommer/NB00.mp3", "Nuclear Bombshell 0: The Peach Blond Bomber")]
        [InlineData("Chapter 01", "Book The 13th - The End", "/media/books/Lemony Snicket/13 - The End/Chapter 01.mp3", "Book The 13th - The End")]
        [InlineData("Track01", "Dark Side of the Sun disc 3", "/media/books/Terry Pratchett/Dark Side of The Sun (alternate edition)/CD3/Dark Side of the Sun disc 3.Track01.mp3", "Dark Side of the Sun disc 3")]
        [InlineData("3 of 3", "Red Rising Saga 5: Dark Age (3 of 3)", "/graphic/Red Rising Saga/5 Dark Age/3 of 3/REDRISING0503P01.mp3", "Red Rising Saga 5: Dark Age (3 of 3)")]
        [InlineData(" Part 01 ", " Jackknife ", "/graphic/Jackknife/JACKKNIFE1P01.mp3", "Jackknife")]
        [InlineData("COLTER02P01", "Colter Farrow 2: Killers of Cimarron", "/graphic/colter farrow/02- Killers of Cimarron/01- killers of cimarron .mp3", "Colter Farrow 2: Killers of Cimarron")]
        [InlineData("CCTANGLEFOOT", "Clockwork Century - Tanglefoot", "/graphic/Clockwork Century/00Tanglefoot/TANGLEFOOT.flac", "Clockwork Century - Tanglefoot")]
        [InlineData("REAMDE", "Reamde: A Novel", "/media/books/Reamde/Reamde.m4b", "Reamde: A Novel")]
        public void AFileLabelGivesWayToTheAlbum(string title, string album, string path, string expected)
        {
            Assert.Equal(expected, AudioBookTagParser.ChooseTitle(title, album, path, folderIsTheBook: true));
        }

        /// <summary>
        /// A part label with no album to fall back on takes the folder the
        /// resolver had already named the book after -- unless that folder is
        /// a label too, or holds other books.
        /// </summary>
        [Theory]
        [InlineData("Part 01", "", "/graphic/Serrano Legacy/03 - Winning Colors/01 - Part 01.mp3", true, "03 - Winning Colors")]
        [InlineData("Part 01", "Part 01", "/graphic/Serrano Legacy/03 - Winning Colors/01 - Part 01.mp3", true, "03 - Winning Colors")]
        [InlineData("Part 2", null, "/graphic/trail of the gunfighter/Book 1 the dawn of fury/Part 2/Trail of the Gunfighter book 1 part 2 of 3.mp3", true, "Part 2")]
        [InlineData("Part 01", "", "/media/books/Brief Cases/01 - Part 01.mp3", false, "Part 01")]
        [InlineData("ROSARIUMBLUEP01", "", "/graphic/Blue Hand Mojo - Hard Times Road/ROSARIUMBLUEP01.mp3", true, "ROSARIUMBLUEP01")]
        public void AFileLabelWithNoAlbumTakesTheBooksOwnFolder(string title, string? album, string path, bool folderIsTheBook, string expected)
        {
            Assert.Equal(expected, AudioBookTagParser.ChooseTitle(title, album, path, folderIsTheBook));
        }

        /// <summary>
        /// A title that names the book stays, whatever the album says. The
        /// rule is biased this way on purpose: a wrong rename hides a book
        /// under a name nobody would look for, while a kept label is merely
        /// untidy.
        /// </summary>
        [Theory]
        [InlineData("A Wizard of Earthsea", "Earthsea Cycle Book 1", "/media/books/Ursula K. Le Guin/The Earthsea Quartet/A Wizard of Earthsea/A Wizard of Earthsea.m4b")]
        [InlineData("Small Favor", null, "/media/books/10 - Small Favor/Small Favor.m4b")]
        [InlineData("Curses", "Curses", "/media/books/Brief Cases/Jim Butcher - Dresden 10.9 - Curses/Curses.mp3")]
        [InlineData("Catch-22", "Catch-22 (Unabridged)", "/media/books/Catch-22/Catch-22.m4b")]
        [InlineData("1984", "Nineteen Eighty-Four", "/media/books/1984/1984.m4b")]
        [InlineData("2001", "2001: A Space Odyssey", "/media/books/2001/2001.m4b")]
        [InlineData("45 Ghost walk", "", "/graphic/Outlanders/45 Ghost walk/OL045P01.mp3")]
        [InlineData("lawlessfrontiersample", "", "/graphic/standalone titles/The Lawless Frontier/lawlessfrontiersample.mp3")]
        [InlineData("E07 006 - Scene 5", "Dungeon Crawler Carl Season 3", "/graphic/Dungeon Crawler Carl/Season 3/E07 006 - Scene 5.mp3")]
        [InlineData("Part One", "Some Book", "/media/books/Some Book/Part One.m4b")]
        [InlineData("REAMDE", "Reamde", "/media/books/Reamde/Reamde.m4b")]
        [InlineData("IT", "It: A Novel", "/media/books/It/IT.m4b")]
        [InlineData("SPQR", "SPQR: A History of Ancient Rome", "/media/books/SPQR/SPQR.m4b")]
        public void ARealTitleIsKept(string title, string? album, string path)
        {
            Assert.Equal(title, AudioBookTagParser.ChooseTitle(title, album, path, folderIsTheBook: true));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void NoTitleStaysNoTitle(string? title)
        {
            Assert.Null(AudioBookTagParser.ChooseTitle(title, "Jackknife", "/graphic/Jackknife/JACKKNIFE1P01.mp3", folderIsTheBook: true));
        }

        [Theory]
        [InlineData("Part 01", true)]
        [InlineData("track 12", true)]
        [InlineData("CD2", true)]
        [InlineData("Disc 3", true)]
        [InlineData("Chapter 01", true)]
        [InlineData("3 of 6", true)]
        [InlineData("01", true)]
        [InlineData("1984", false)]
        [InlineData("Part One", false)]
        [InlineData("Part 2 of the story", false)]
        [InlineData("Track 1 Records", false)]
        public void OnlyANumberedLabelIsALabel(string value, bool expected)
        {
            Assert.Equal(expected, AudioBookTagParser.IsPartLabel(value));
        }

        [Theory]
        [InlineData("STORMLIGHT0301P01", true)]
        [InlineData("ITRAVELBYNIGHT", true)]
        [InlineData("NB00", true)]
        [InlineData("GOSPEL-MARKP01", true)]
        [InlineData("1984", false)]
        [InlineData("Catch-22", false)]
        [InlineData("IT", false)]
        [InlineData("SPQR", false)]
        [InlineData("lawlessfrontiersample", false)]
        [InlineData("E07 006 - Scene 5", false)]
        public void OnlyCapitalsAndDigitsAreACode(string value, bool expected)
        {
            Assert.Equal(expected, AudioBookTagParser.IsCatalogueCode(value));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void NoNameIsNoPerson(string? value)
        {
            Assert.Empty(AudioBookTagParser.SplitNames(value));
        }
    }
}

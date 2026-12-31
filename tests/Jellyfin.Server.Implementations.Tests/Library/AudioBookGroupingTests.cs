using System.Collections.Generic;
using System.Linq;
using Emby.Naming.AudioBook;
using Emby.Server.Implementations.Library.Resolvers.Audio;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library
{
    /// <summary>
    /// Whether a folder of numbered files is one book or a series of them.
    /// </summary>
    /// <remarks>
    /// Every case here is taken from a real library. The series cases are the
    /// ones that matter: grouping those hid 156 books behind 46 items, which is
    /// what this exists to prevent.
    /// </remarks>
    public class AudioBookGroupingTests
    {
        private static IReadOnlyList<AudioBookFileInfo> Files(params string[] names)
            => names.Select(n => new AudioBookFileInfo(n, "m4b")).ToList();

        // MARK: one book

        [Fact]
        public void SharedStemWithTrailingNumbers_IsOneBook()
        {
            Assert.True(AudioBookGrouping.IsOneBook(Files(
                "/b/Apocalypse Redux, Book One - 01.m4b",
                "/b/Apocalypse Redux, Book One - 02.m4b",
                "/b/Apocalypse Redux, Book One - 48.m4b")));
        }

        [Fact]
        public void HyphenNumberedWithNoSpace_IsOneBook()
        {
            Assert.True(AudioBookGrouping.IsOneBook(Files(
                "/b/Animals in Translation-01.ogg",
                "/b/Animals in Translation-238.ogg")));
        }

        /// <summary>Two discs of one book still reduce to the same stem.</summary>
        [Fact]
        public void FilesSpanningSeveralDiscs_IsOneBook()
        {
            Assert.True(AudioBookGrouping.IsOneBook(Files(
                "/b/Animals in Translation CD1 - 01.ogg",
                "/b/Animals in Translation CD1 - 20.ogg",
                "/b/Animals in Translation CD2 - 01.ogg")));
        }

        /// <summary>
        /// Files named only by their number carry no evidence of being different
        /// books, so they stay together.
        /// </summary>
        [Fact]
        public void BareNumbers_IsOneBook()
        {
            Assert.True(AudioBookGrouping.IsOneBook(Files("/b/01.m4b", "/b/02.m4b", "/b/03.m4b")));
        }

        [Fact]
        public void ASingleFile_IsOneBook()
        {
            Assert.True(AudioBookGrouping.IsOneBook(Files("/b/Storm Front.m4b")));
        }

        // MARK: several books

        /// <summary>
        /// The regression this was written for: fifteen novels in one folder,
        /// collapsed into a single 462-hour item with fourteen books hidden.
        /// </summary>
        [Fact]
        public void NumberedSeriesOfDistinctTitles_IsNotOneBook()
        {
            Assert.False(AudioBookGrouping.IsOneBook(Files(
                "/b/00 - New Spring.m4b",
                "/b/01 - The Eye of the World.m4b",
                "/b/02 - The Great Hunt.m4b",
                "/b/03 - The Dragon Reborn.m4b")));
        }

        [Fact]
        public void TwoDifferentNovels_IsNotOneBook()
        {
            Assert.False(AudioBookGrouping.IsOneBook(Files(
                "/b/1 - Jedi Search.m4b",
                "/b/2 - Dark Apprentice.m4b")));
        }

        /// <summary>
        /// A series numbered by a trailing digit in its own title. Deleting the
        /// digits makes both of these "Dungeon Life"; keeping a placeholder for
        /// each run is what tells them apart.
        /// </summary>
        [Fact]
        public void SeriesNumberedByATrailingDigitInTheTitle_IsNotOneBook()
        {
            Assert.False(AudioBookGrouping.IsOneBook(Files(
                "/b/01 - Dungeon Life.m4b",
                "/b/02 - Dungeon Life 2.m4b")));
        }

        /// <summary>Two halves of one book, which must still group.</summary>
        [Fact]
        public void NumberedPartsOfOneTitle_IsOneBook()
        {
            Assert.True(AudioBookGrouping.IsOneBook(Files(
                "/b/Adulthood Rites Part 1.m4b",
                "/b/Adulthood Rites Part 2.m4b")));
        }

        /// <summary>A shared prefix is not enough when the titles still differ.</summary>
        [Fact]
        public void SharedSeriesPrefixWithDifferentTitles_IsNotOneBook()
        {
            Assert.False(AudioBookGrouping.IsOneBook(Files(
                "/b/Star Wars 01 - Heir to the Empire.m4b",
                "/b/Star Wars 02 - Dark Force Rising.m4b")));
        }

        // MARK: names and order

        [Fact]
        public void TwoContainersOfOneRecording_AreNotDistinct()
        {
            Assert.False(AudioBookGrouping.HaveDistinctNames(Files(
                "/b/Cultivation.m4b",
                "/b/Cultivation.mp3")));
        }

        [Fact]
        public void PartsOfOneBook_AreDistinct()
        {
            Assert.True(AudioBookGrouping.HaveDistinctNames(Files(
                "/b/WINDSWEPT01P01.mp3",
                "/b/WINDSWEPT01P02.mp3")));
        }

        [Fact]
        public void OrderByName_ReadsDigitsAsNumbers()
        {
            var ordered = AudioBookGrouping.OrderByName(Files(
                "/b/Nation 10.mp3",
                "/b/Nation 2.mp3",
                "/b/nation 1.mp3",
                "/b/Nation 09.mp3"));

            Assert.Equal(
                new[] { "/b/nation 1.mp3", "/b/Nation 2.mp3", "/b/Nation 09.mp3", "/b/Nation 10.mp3" },
                ordered.Select(f => f.Path).ToArray());
        }
    }
}

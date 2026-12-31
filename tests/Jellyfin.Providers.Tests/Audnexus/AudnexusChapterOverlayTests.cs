using System;
using System.Linq;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Books.Audnexus;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// When Audible's chapter list may replace a book's own, and how it lands.
    /// </summary>
    /// <remarks>
    /// Same posture as <see cref="AudnexusMatchTests"/>: most of these assert a
    /// refusal. Chapters from the wrong edition land every title in the wrong
    /// place, which is worse than the file-named placeholders they replace.
    /// </remarks>
    public class AudnexusChapterOverlayTests
    {
        private static AudnexusChapters Remote(params (string Title, long StartMs, long LengthMs)[] chapters)
            => new AudnexusChapters
            {
                Chapters = chapters
                    .Select(c => new AudnexusChapter { Title = c.Title, StartOffsetMs = c.StartMs, LengthMs = c.LengthMs })
                    .ToArray()
            };

        private static ChapterInfo Chapter(string name) => new ChapterInfo { Name = name };

        // MARK: whether to overlay at all

        [Fact]
        public void ShouldOverlay_NoChapters_SaysYes()
        {
            Assert.True(AudnexusChapterOverlay.ShouldOverlay(Array.Empty<ChapterInfo>(), "/books/Book.m4b", Array.Empty<string>()));
            Assert.True(AudnexusChapterOverlay.ShouldOverlay(null, "/books/Book.m4b", null));
        }

        [Fact]
        public void ShouldOverlay_ChapterNamedAfterAPart_SaysYes()
        {
            var existing = new[] { Chapter("Prologue"), Chapter("Book - 12") };

            Assert.True(AudnexusChapterOverlay.ShouldOverlay(
                existing,
                "/books/Book - 01.mp3",
                new[] { "/books/Book - 12.mp3" }));
        }

        [Fact]
        public void ShouldOverlay_ChapterNamedAfterTheFirstFile_SaysYes()
        {
            var existing = new[] { Chapter("Book - 01"), Chapter("Chapter 2: Away") };

            Assert.True(AudnexusChapterOverlay.ShouldOverlay(
                existing,
                "/books/Book - 01.mp3",
                new[] { "/books/Book - 02.mp3" }));
        }

        [Fact]
        public void ShouldOverlay_RealNamesThroughout_SaysNo()
        {
            var existing = new[] { Chapter("Chapter 1: Home"), Chapter("Chapter 2: Away") };

            Assert.False(AudnexusChapterOverlay.ShouldOverlay(
                existing,
                "/books/Book.m4b",
                Array.Empty<string>()));
        }

        // MARK: laying the timeline down

        [Fact]
        public void Map_AgreeingRuntime_CarriesTitlesAndOffsets()
        {
            // Three twenty-minute chapters; the local recording runs the same hour.
            var remote = Remote(("One", 0, 1_200_000), ("Two", 1_200_000, 1_200_000), ("Three", 2_400_000, 1_200_000));

            var mapped = AudnexusChapterOverlay.Map(remote, TimeSpan.FromMinutes(60).Ticks);

            Assert.Equal(3, mapped.Count);
            Assert.Equal("Two", mapped[1].Name);
            Assert.Equal(TimeSpan.FromMinutes(20).Ticks, mapped[1].StartPositionTicks);
        }

        [Fact]
        public void Map_DifferentEdition_RefusesWhole()
        {
            var remote = Remote(("One", 0, 1_200_000), ("Two", 1_200_000, 1_200_000));

            // Twice the length is another recording, not trimming differences.
            Assert.Empty(AudnexusChapterOverlay.Map(remote, TimeSpan.FromMinutes(80).Ticks));
        }

        [Fact]
        public void Map_UnknownLocalRuntime_Refuses()
        {
            var remote = Remote(("One", 0, 1_200_000));

            // An unknown length is not permission to lay offsets over it.
            Assert.Empty(AudnexusChapterOverlay.Map(remote, null));
            Assert.Empty(AudnexusChapterOverlay.Map(remote, 0));
        }

        [Fact]
        public void Map_NothingPublished_Refuses()
        {
            Assert.Empty(AudnexusChapterOverlay.Map(null, TimeSpan.FromMinutes(60).Ticks));
            Assert.Empty(AudnexusChapterOverlay.Map(new AudnexusChapters(), TimeSpan.FromMinutes(60).Ticks));
        }

        [Fact]
        public void Map_BlankTitle_NumbersTheChapter()
        {
            var remote = Remote((" ", 0, 600_000), ("Named", 600_000, 600_000));

            var mapped = AudnexusChapterOverlay.Map(remote, TimeSpan.FromMinutes(20).Ticks);

            Assert.Equal("Chapter 1", mapped[0].Name);
            Assert.Equal("Named", mapped[1].Name);
        }

        [Fact]
        public void Map_OutOfOrderInput_SortsByOffset()
        {
            var remote = Remote(("Second", 600_000, 600_000), ("First", 0, 600_000));

            var mapped = AudnexusChapterOverlay.Map(remote, TimeSpan.FromMinutes(20).Ticks);

            Assert.Equal("First", mapped[0].Name);
            Assert.Equal(0, mapped[0].StartPositionTicks);
        }
    }
}

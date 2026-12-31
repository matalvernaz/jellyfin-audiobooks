using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Books.Audnexus;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// A split book whose files are its chapters takes another edition's chapter
    /// names by the shape of the two lists, measured on this server's books
    /// (2026-10-08): the per-file lengths are Jellyfin's, the chapter lists audnex.us's.
    /// </summary>
    public class AudnexusChapterShapeTests
    {
        private static readonly JsonSerializerOptions _json = new() { PropertyNameCaseInsensitive = true };

        private static Book Load(string name)
        {
            var book = JsonSerializer.Deserialize<Book>(File.ReadAllText(Path.Combine("Test Data", "Audnexus", "shape-" + name + ".json")), _json)!;
            var folder = Path.GetDirectoryName(book.FirstFile)!;
            var extension = Path.GetExtension(book.FirstFile);
            book.Files = book.ChapterNames.Select(stem => Path.Combine(folder, stem + extension)).ToList();
            book.Chapters = book.ChapterNames.Zip(book.ChapterStartsTicks, (stem, start) => new ChapterInfo { Name = stem, StartPositionTicks = start }).ToList();
            return book;
        }

        private static IReadOnlyList<long> Lengths(Book book)
            => AudnexusChapterShape.FileLengths(book.Chapters, book.Files[0], book.Files.Skip(1).ToList(), book.RunTimeTicks)!;

        [Fact]
        public void TheBfgTakesTheOtherEditionsChapterNames()
        {
            var bfg = Load("bfg");

            var match = AudnexusChapterShape.Match(Lengths(bfg), bfg.Audnex.Chapters);

            // David Walliams' 24 files against Samantha Bond's 24 chapters, credits
            // left out: 22 of 24 within 15%, the first and the last carry the credits.
            Assert.NotNull(match);
            Assert.Equal(0, match.Offset);
            Assert.Equal(new[] { 0, 23 }, match.Off);
            Assert.Equal(new[] { "Chapter 1: The Witching Hour", "Chapter 2: Who?", "Chapter 3: The Snatch" }, match.Titles.Take(3));
            Assert.Equal("Chapter 24: The Author", match.Titles[^1]);
        }

        /// <summary>
        /// The ratio is the edition's chapter length over the file's. The other way up, the BFG's
        /// files 8 and 9 stray 15.1% and 16.3% from the median and the book would be refused.
        /// </summary>
        [Fact]
        public void TheRatioIsTheChaptersLengthOverTheFilesAndTheBfgIsCloseToTheLine()
        {
            var bfg = Load("bfg");
            var lengths = Lengths(bfg);
            var chapters = bfg.Audnex.Chapters.Where(chapter => !AudnexusChapterShape.IsCredits(chapter.Title)).ToList();
            var ratios = lengths.Select((ticks, i) => chapters[i].LengthMs * 10_000.0 / ticks).ToList();
            var median = ratios.Skip(1).Take(22).OrderBy(r => r).Skip(10).Take(2).Average();
            var inverse = lengths.Select((ticks, i) => ticks / (chapters[i].LengthMs * 10_000.0)).ToList();
            var inverseMedian = inverse.Skip(1).Take(22).OrderBy(r => r).Skip(10).Take(2).Average();

            Assert.InRange(Math.Abs((ratios[8] / median) - 1), 0.13, AudnexusChapterShape.LengthTolerance);
            Assert.True(Math.Abs((inverse[7] / inverseMedian) - 1) > AudnexusChapterShape.LengthTolerance);
            Assert.True(Math.Abs((inverse[8] / inverseMedian) - 1) > AudnexusChapterShape.LengthTolerance);
        }

        [Fact]
        public void BloodWorldFitsOneChapterInAfterTheEpigraph()
        {
            var book = Load("blood-world");

            var match = AudnexusChapterShape.Match(Lengths(book), book.Audnex.Chapters);

            Assert.NotNull(match);
            Assert.Equal(62, book.Files.Count);
            Assert.Equal(1, match.Offset);
            Assert.Equal(new[] { "Chapter 1", "Chapter 2", "Chapter 3" }, match.Titles.Take(3));
            Assert.Equal("Chapter 62", match.Titles[^1]);
        }

        [Fact]
        public void UnboundFitsChapterForChapter()
        {
            var book = Load("unbound");

            var match = AudnexusChapterShape.Match(Lengths(book), book.Audnex.Chapters);

            Assert.NotNull(match);
            Assert.Equal(0, match.Offset);
            Assert.Equal(41, match.Titles.Count);
            Assert.Empty(match.Off);
        }

        /// <summary>The book the app's own rule misses: credits, an epigraph and a preview around 78 chapters.</summary>
        [Fact]
        public void StormWorldFitsWithOnlyItsLastFileOff()
        {
            var book = Load("storm-world");

            var match = AudnexusChapterShape.Match(Lengths(book), book.Audnex.Chapters);

            Assert.NotNull(match);
            Assert.Equal(78, book.Files.Count);
            Assert.Equal(1, match.Offset);
            Assert.Equal(new[] { 77 }, match.Off);
            Assert.Equal(new[] { "Chapter 1", "Chapter 2", "Chapter 3" }, match.Titles.Take(3));
            Assert.Equal("Chapter 78", match.Titles[^1]);
        }

        /// <summary>A CD rip: its 67 tracks are not the edition's chapters anywhere in the list.</summary>
        [Fact]
        public void InheritanceIsACdRipAndIsRefused()
        {
            var book = Load("inheritance");
            var lengths = Lengths(book);

            Assert.Null(AudnexusChapterShape.Match(lengths, book.Audnex.Chapters));
            var chapters = book.Audnex.Chapters.Where(chapter => !AudnexusChapterShape.IsCredits(chapter.Title)).ToList();
            var fewestOff = Enumerable.Range(0, chapters.Count - lengths.Count + 1).Min(offset =>
            {
                var ratios = lengths.Select((ticks, i) => chapters[offset + i].LengthMs * 10_000.0 / ticks).ToList();
                var middle = ratios.Skip(1).Take(lengths.Count - 2).OrderBy(r => r).ToList();
                var median = (middle[(middle.Count - 1) / 2] + middle[middle.Count / 2]) / 2;
                return Enumerable.Range(1, lengths.Count - 2).Count(i => Math.Abs((ratios[i] / median) - 1) > AudnexusChapterShape.LengthTolerance);
            });
            Assert.True(fewestOff >= 40, "fewest files off at any offset: " + fewestOff);
        }

        /// <summary>
        /// Found by the dry run over this server's books (2026-10-09): three equal hour-long parts
        /// against Audible's ten chapters. The one middle file fitted chapter 3 within 25%, the ends
        /// are let off, and the parts were about to be called chapters 2, 3 and 4. The run of
        /// chapters has to account for the files' time as well.
        /// </summary>
        [Fact]
        public void ThreeEqualPartsAreNotTakenForThreeOfTenChapters()
        {
            var poodle = Load("purloined-poodle");

            Assert.Equal(3, poodle.Files.Count);
            Assert.Null(AudnexusChapterShape.Match(Lengths(poodle), poodle.Audnex.Chapters));
        }

        [Fact]
        public void OneMiddleFileOffIsEnoughToRefuse()
        {
            var lengths = Enumerable.Range(0, 10).Select(i => (long)(600 + (i * 37)) * TimeSpan.TicksPerSecond).ToList();
            var chapters = lengths.Select((ticks, i) => Chapter("Chapter " + (i + 1), ticks / TimeSpan.TicksPerMillisecond)).ToList();
            chapters[5].LengthMs = (long)(chapters[5].LengthMs * 1.2);

            Assert.Null(AudnexusChapterShape.Match(lengths, Timeline(chapters)));
        }

        [Fact]
        public void TheFirstAndLastFilesMayCarryWhatTheEditionPutsAround()
        {
            var lengths = Enumerable.Range(0, 10).Select(i => (long)(600 + (i * 37)) * TimeSpan.TicksPerSecond).ToList();
            var chapters = lengths.Select((ticks, i) => Chapter("Chapter " + (i + 1), ticks / TimeSpan.TicksPerMillisecond)).ToList();
            chapters[0].LengthMs /= 2;
            chapters[9].LengthMs *= 2;

            var match = AudnexusChapterShape.Match(lengths, Timeline(chapters));

            Assert.NotNull(match);
            Assert.Equal(new[] { 0, 9 }, match.Off);
        }

        [Fact]
        public void CreditsAreLeftOutOfTheList()
        {
            Assert.True(AudnexusChapterShape.IsCredits("Opening Credits"));
            Assert.True(AudnexusChapterShape.IsCredits("End Credits"));
            Assert.True(AudnexusChapterShape.IsCredits("closing credits"));
            Assert.True(AudnexusChapterShape.IsCredits("Credits"));
            Assert.False(AudnexusChapterShape.IsCredits("Epigraph"));
            Assert.False(AudnexusChapterShape.IsCredits("The Credits Roll"));
            Assert.False(AudnexusChapterShape.IsCredits(null));
        }

        /// <summary>
        /// Three long parts against three short chapters: the one middle file is its own
        /// median, so how long the chapters run against the files has to be checked too.
        /// </summary>
        [Fact]
        public void ThreeLongPartsAreNotTakenForThreeShortChapters()
        {
            var lengths = new[] { 4L, 4L, 4L }.Select(hours => hours * TimeSpan.TicksPerHour).ToList();
            var chapters = Enumerable.Range(1, 3).Select(n => Chapter("Chapter " + n, 18 * 60 * 1000)).ToList();

            Assert.Null(AudnexusChapterShape.Match(lengths, Timeline(chapters)));
        }

        /// <summary>
        /// The same total, laid out the other way round: the run accounts for the files' time,
        /// but the middle file runs five times its chapter. Its own median says nothing of that.
        /// </summary>
        [Fact]
        public void AMiddleFileFiveTimesItsChapterIsRefusedThoughTheTotalsAgree()
        {
            var lengths = new[] { 10L, 100L, 10L }.Select(minutes => minutes * TimeSpan.TicksPerMinute).ToList();
            var chapters = new[] { Chapter("Chapter 1", 50 * 60_000), Chapter("Chapter 2", 20 * 60_000), Chapter("Chapter 3", 50 * 60_000) };

            Assert.Null(AudnexusChapterShape.Match(lengths, Timeline(chapters)));
        }

        [Fact]
        public void FilesThatFitInTwoPlacesAreNoAnswer()
        {
            var lengths = Enumerable.Repeat(600L * TimeSpan.TicksPerSecond, 10).ToList();
            var chapters = Enumerable.Range(1, 11).Select(n => Chapter("Chapter " + n, 600_000)).ToList();

            Assert.Null(AudnexusChapterShape.Match(lengths, Timeline(chapters)));
        }

        [Fact]
        public void FewerThanThreeFilesAreNeverCompared()
        {
            var lengths = new[] { 600L, 700L }.Select(seconds => seconds * TimeSpan.TicksPerSecond).ToList();
            var chapters = new[] { Chapter("Chapter 1", 600_000), Chapter("Chapter 2", 700_000) };

            Assert.Null(AudnexusChapterShape.Match(lengths, Timeline(chapters)));
        }

        [Fact]
        public void OnlyABookWhoseChaptersAreExactlyItsFilesIsShaped()
        {
            var bfg = Load("bfg");
            var parts = bfg.Files.Skip(1).ToList();

            Assert.Equal(24, AudnexusChapterShape.FileLengths(bfg.Chapters, bfg.Files[0], parts, bfg.RunTimeTicks)!.Count);

            // A file with chapters of its own adds rows: never touched.
            var withOwn = bfg.Chapters.ToList();
            withOwn.Insert(3, new ChapterInfo { Name = "Chapter 3: The Snatch", StartPositionTicks = withOwn[2].StartPositionTicks + 1000 });
            Assert.Null(AudnexusChapterShape.FileLengths(withOwn, bfg.Files[0], parts, bfg.RunTimeTicks));

            // A chapter named otherwise, even one, is not a file's.
            var renamed = bfg.Chapters.Select(chapter => new ChapterInfo { Name = chapter.Name, StartPositionTicks = chapter.StartPositionTicks }).ToList();
            renamed[5].Name = "Chapter 6: The Giants";
            Assert.Null(AudnexusChapterShape.FileLengths(renamed, bfg.Files[0], parts, bfg.RunTimeTicks));

            Assert.Null(AudnexusChapterShape.FileLengths(bfg.Chapters, bfg.Files[0], parts, null));
            Assert.Null(AudnexusChapterShape.FileLengths(bfg.Chapters.Take(2).ToList(), bfg.Files[0], parts.Take(1).ToList(), bfg.RunTimeTicks));
        }

        /// <summary>The other edition's offsets are wrong for this recording; only the names move.</summary>
        [Fact]
        public void RenamingKeepsEveryFilesOwnStart()
        {
            var bfg = Load("bfg");
            var match = AudnexusChapterShape.Match(Lengths(bfg), bfg.Audnex.Chapters)!;

            var renamed = AudnexusChapterShape.Rename(bfg.Chapters, match.Titles);

            Assert.Equal(bfg.Chapters.Select(chapter => chapter.StartPositionTicks), renamed.Select(chapter => chapter.StartPositionTicks));
            Assert.Equal(match.Titles, renamed.Select(chapter => chapter.Name));
            Assert.NotEqual(
                bfg.Audnex.Chapters.Where(chapter => !AudnexusChapterShape.IsCredits(chapter.Title)).Select(chapter => chapter.StartOffsetMs * TimeSpan.TicksPerMillisecond),
                renamed.Select(chapter => chapter.StartPositionTicks));
        }

        private static AudnexusChapter Chapter(string title, long lengthMs) => new() { Title = title, LengthMs = lengthMs };

        private static List<AudnexusChapter> Timeline(IEnumerable<AudnexusChapter> chapters)
        {
            var list = chapters.ToList();
            var at = 0L;
            foreach (var chapter in list)
            {
                chapter.StartOffsetMs = at;
                at += chapter.LengthMs;
            }

            return list;
        }

        /// <summary>A measured book: its chapters as Jellyfin holds them and audnex.us's list for the edition Audible sells.</summary>
        private sealed class Book
        {
            public string BookName { get; set; } = string.Empty;

            public string Asin { get; set; } = string.Empty;

            public long RunTimeTicks { get; set; }

            public string FirstFile { get; set; } = string.Empty;

            public long[] ChapterStartsTicks { get; set; } = Array.Empty<long>();

            public string[] ChapterNames { get; set; } = Array.Empty<string>();

            public AudnexusChapters Audnex { get; set; } = new();

            public List<string> Files { get; set; } = new();

            public List<ChapterInfo> Chapters { get; set; } = new();
        }
    }
}

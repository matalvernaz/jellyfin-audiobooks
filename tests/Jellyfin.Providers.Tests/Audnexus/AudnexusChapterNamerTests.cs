using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Books.Audnexus;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Audnexus
{
    /// <summary>
    /// Which editions a book's files are compared with, and what is remembered so a
    /// refresh does not ask Audible again.
    /// </summary>
    public class AudnexusChapterNamerTests
    {
        private const string Folder = "/media/books/Roald Dahl/The BFG";

        private static readonly string _bfgChapters = JsonDocument.Parse(File.ReadAllText(Path.Combine("Test Data", "Audnexus", "shape-bfg.json"))).RootElement.GetProperty("audnex").GetRawText();

        private static (AudioBook Book, List<ChapterInfo> Chapters) Bfg(string name = "The BFG (Unabridged)", params string[] artists)
        {
            var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine("Test Data", "Audnexus", "shape-bfg.json"))).RootElement;
            var stems = fixture.GetProperty("chapterNames").EnumerateArray().Select(stem => stem.GetString()!).ToList();
            var starts = fixture.GetProperty("chapterStartsTicks").EnumerateArray().Select(start => start.GetInt64()).ToList();
            var book = new AudioBook
            {
                Id = Guid.NewGuid(),
                Name = name,
                Album = name,
                AlbumArtists = artists.Length == 0 ? new[] { "Roald Dahl" } : artists,
                Artists = artists.Length == 0 ? new[] { "Roald Dahl" } : artists,
                Path = Folder + "/" + stems[0] + ".m4b",
                AdditionalParts = stems.Skip(1).Select(stem => Folder + "/" + stem + ".m4b").ToArray(),
                RunTimeTicks = fixture.GetProperty("runTimeTicks").GetInt64(),
            };
            return (book, stems.Zip(starts, (stem, start) => new ChapterInfo { Name = stem, StartPositionTicks = start }).ToList());
        }

        private static string Search(params (string Asin, string Title, int Minutes)[] products)
            => JsonSerializer.Serialize(new
            {
                products = products.Select(p => new { asin = p.Asin, title = p.Title, runtime_length_min = p.Minutes, authors = new[] { new { name = "Roald Dahl" } } }),
                total_results = products.Length,
            });

        [Fact]
        public async Task ABookWithNoAsinIsFoundByTitleAndNamedByTheEditionThatFits()
        {
            var audible = new Audible();
            audible.Searches["The BFG"] = Search(("B0GHDF2T3J", "The BFG", 271), ("B0CS4XT7BG", "The BFG", 272));
            audible.Chapters[("B0CS4XT7BG", "us")] = _bfgChapters;
            var (namer, store, _) = Namer(audible);
            var (book, chapters) = Bfg();

            var named = await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken);

            Assert.NotNull(named);
            Assert.Equal("Chapter 1: The Witching Hour", named[0].Name);
            Assert.Equal("Chapter 24: The Author", named[^1].Name);
            Assert.Equal(chapters.Select(chapter => chapter.StartPositionTicks), named.Select(chapter => chapter.StartPositionTicks));

            // "(Unabridged)" is the file's, not the title's: the catalogue finds nothing with it.
            Assert.Contains(audible.Asked, url => url.Contains("title=The%20BFG&", StringComparison.Ordinal));
            Assert.DoesNotContain(audible.Asked, url => url.Contains("Unabridged", StringComparison.Ordinal));

            // Closest running time first; the other edition is tried when it has no list.
            Assert.True(audible.Asked.FindIndex(url => url.Contains("B0GHDF2T3J", StringComparison.Ordinal)) < audible.Asked.FindIndex(url => url.Contains("B0CS4XT7BG", StringComparison.Ordinal)));

            var record = Assert.Single(store.Books);
            Assert.True(record.Named);
            Assert.Equal("B0CS4XT7BG", record.Asin);
            Assert.Equal(book.Id, record.ItemId);
            Assert.Equal(24, record.Titles.Length);
        }

        [Fact]
        public async Task ARefreshPutsTheNamesBackWithoutAskingAudibleAgain()
        {
            var audible = new Audible();
            audible.Searches["The BFG"] = Search(("B0CS4XT7BG", "The BFG", 272));
            audible.Chapters[("B0CS4XT7BG", "us")] = _bfgChapters;
            var (namer, _, _) = Namer(audible);
            var (book, chapters) = Bfg();
            await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken);
            var asked = audible.Asked.Count;

            // A full refresh lays the file names down again; the names come back from the record.
            var again = await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken);

            Assert.Equal(asked, audible.Asked.Count);
            Assert.NotNull(again);
            Assert.Equal("Chapter 2: Who?", again[1].Name);
        }

        [Fact]
        public async Task ABookNothingFitsIsNotSearchedForAgainForThirtyDays()
        {
            var audible = new Audible();
            var (namer, store, clock) = Namer(audible);
            var (book, chapters) = Bfg();

            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            var asked = audible.Asked.Count;
            Assert.True(asked > 0);
            var record = Assert.Single(store.Books);
            Assert.False(record.Named);
            Assert.False(string.IsNullOrEmpty(record.Reason));

            clock.Advance(TimeSpan.FromDays(29));
            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            Assert.Equal(asked, audible.Asked.Count);

            clock.Advance(TimeSpan.FromDays(2));
            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            Assert.True(audible.Asked.Count > asked);
        }

        [Fact]
        public async Task OtherFilesAreComparedAfresh()
        {
            var audible = new Audible();
            var (namer, _, _) = Namer(audible);
            var (book, chapters) = Bfg();
            await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken);
            var asked = audible.Asked.Count;

            book.RunTimeTicks += TimeSpan.TicksPerMinute;
            await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken);

            Assert.True(audible.Asked.Count > asked);
        }

        [Fact]
        public async Task AKnownAsinIsTheOnlyEditionCompared()
        {
            var audible = new Audible();
            var (namer, _, _) = Namer(audible);
            var (book, chapters) = Bfg();
            var known = JsonSerializer.Deserialize<AudnexusChapters>(_bfgChapters)!;

            var named = await namer.NameAsync(book, chapters, "B0CS4T5Z4M", known, TestContext.Current.CancellationToken);

            Assert.NotNull(named);
            Assert.Empty(audible.Asked);
        }

        [Fact]
        public async Task AnEditionOfAnotherLengthIsNotCompared()
        {
            var audible = new Audible();
            audible.Searches["The BFG"] = Search(("B0LONGER01", "The BFG", 400));
            audible.Chapters[("B0LONGER01", "ca")] = _bfgChapters;
            var (namer, _, _) = Namer(audible);
            var (book, chapters) = Bfg();

            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            Assert.DoesNotContain(audible.Asked, url => url.Contains("audnex", StringComparison.Ordinal));
        }

        [Fact]
        public async Task AnEditionByAnotherAuthorIsNotCompared()
        {
            var audible = new Audible();
            audible.Searches["The BFG"] = JsonSerializer.Serialize(new
            {
                products = new[] { new { asin = "B0OTHER001", title = "The BFG", runtime_length_min = 270, authors = new[] { new { name = "Somebody Else" } } } },
                total_results = 1,
            });
            audible.Chapters[("B0OTHER001", "ca")] = _bfgChapters;
            var (namer, _, _) = Namer(audible);
            var (book, chapters) = Bfg();

            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            Assert.DoesNotContain(audible.Asked, url => url.Contains("audnex", StringComparison.Ordinal));
        }

        /// <summary>GraphicAudio is credited as the artist on most of /graphic; Audible credits the writer, so the search could only come back empty.</summary>
        [Fact]
        public async Task ABookCreditedToItsProducerIsNotSearchedFor()
        {
            var audible = new Audible();
            var (namer, _, _) = Namer(audible);
            var (book, chapters) = Bfg("The BFG", "GraphicAudio", "Graphic Audio LLC.");

            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            Assert.Empty(audible.Asked);
        }

        [Fact]
        public async Task ABookWhoseFilesHaveChaptersOfTheirOwnIsLeftAlone()
        {
            var audible = new Audible();
            var (namer, store, _) = Namer(audible);
            var (book, chapters) = Bfg();
            chapters.Insert(1, new ChapterInfo { Name = "Chapter 1: The Witching Hour", StartPositionTicks = 10_000_000 });

            Assert.Null(await namer.NameAsync(book, chapters, null, null, TestContext.Current.CancellationToken));
            Assert.Empty(audible.Asked);
            Assert.Empty(store.Books);
        }

        [Theory]
        [InlineData("The BFG (Unabridged)", "The BFG")]
        [InlineData("Unbound 01-41", "Unbound 01-41|Unbound")]
        [InlineData("Blood World: Undying Mercenaries, Book 8", "Blood World")]
        [InlineData("04 - Inheritance", "Inheritance")]
        [InlineData("Inheritance Cycle Book 4", "Inheritance Cycle Book 4|Inheritance Cycle")]
        [InlineData("[Track 01]", "")]
        [InlineData("Fahrenheit 451", "Fahrenheit 451|Fahrenheit")]
        [InlineData("Lightyear - Part 1", "Lightyear - Part 1|Lightyear")]
        [InlineData("Mother of Learning (Jack Voraces)", "Mother of Learning")]
        public void TitlesAreSearchedWithoutWhatTheFilesAddToThem(string title, string terms)
        {
            Assert.Equal(terms.Length == 0 ? Array.Empty<string>() : terms.Split('|'), AudnexusChapterNamer.SearchTerms(title));
        }

        [Theory]
        [InlineData("GraphicAudio", true)]
        [InlineData("Graphic Audio LLC.", true)]
        [InlineData("Graphic Audio, LLC", true)]
        [InlineData("Roald Dahl", false)]
        [InlineData("", false)]
        public void GraphicAudioIsAProducerNotAnAuthor(string name, bool producer)
        {
            Assert.Equal(producer, AudnexusChapterNamer.IsProducer(name));
        }

        private static (AudnexusChapterNamer Namer, Saved Store, Clock Clock) Namer(Audible audible)
        {
            var store = new Saved();
            var configuration = new Mock<IConfigurationManager>();
            configuration.Setup(c => c.GetConfiguration(AudibleChapterShapeConfigurationStore.Key)).Returns(() => store.Current);
            configuration.Setup(c => c.SaveConfiguration(AudibleChapterShapeConfigurationStore.Key, It.IsAny<object>()))
                .Callback<string, object>((_, saved) => store.Current = (AudibleChapterShapeConfiguration)saved);
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(audible, false));
            var clock = new Clock();
            var api = new AudnexusApi(factory.Object, NullLogger<AudnexusApi>.Instance);
            var namer = new AudnexusChapterNamer(api, configuration.Object, NullLogger.Instance, clock);
            return (namer, store, clock);
        }

        /// <summary>The records as the namer last saved them.</summary>
        private sealed class Saved
        {
            public AudibleChapterShapeConfiguration Current { get; set; } = new();

            public AudibleChapterShapeRecord[] Books => Current.Books;
        }

        /// <summary>A clock the test moves by hand.</summary>
        private sealed class Clock : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => _now;

            public void Advance(TimeSpan by) => _now += by;
        }

        /// <summary>Audible's catalogue and audnex.us, answering from what the test put in.</summary>
        private sealed class Audible : HttpMessageHandler
        {
            private readonly object _askedLock = new();

            public ConcurrentDictionary<string, string> Searches { get; } = new(StringComparer.Ordinal);

            public ConcurrentDictionary<(string Asin, string Region), string> Chapters { get; } = new();

            public List<string> Asked { get; } = new();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var uri = request.RequestUri!;
                lock (_askedLock)
                {
                    Asked.Add(uri.AbsoluteUri);
                }

                var query = HttpUtility.ParseQueryString(uri.Query);
                string? body = null;
                if (uri.AbsolutePath.EndsWith("/catalog/products", StringComparison.Ordinal))
                {
                    body = Searches.TryGetValue(query["title"] ?? string.Empty, out var found) ? found : JsonSerializer.Serialize(new { products = Array.Empty<object>(), total_results = 0 });
                }
                else if (uri.AbsolutePath.StartsWith("/books/", StringComparison.Ordinal) && uri.AbsolutePath.EndsWith("/chapters", StringComparison.Ordinal))
                {
                    var asin = uri.AbsolutePath.Split('/')[2];
                    Chapters.TryGetValue((asin, query["region"] ?? string.Empty), out body);
                }

                return Task.FromResult(body is null
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }
    }
}

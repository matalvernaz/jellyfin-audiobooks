using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// An episode lands in its folder under its folder's kind of name, whole or not at all.
    /// </summary>
    public sealed class PodcastDownloaderTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "podcast-downloader-" + Guid.NewGuid().ToString("N"));

        public PodcastDownloaderTests()
        {
            Directory.CreateDirectory(_folder);
        }

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        [Fact]
        public async Task TheEpisodeLandsWholeUnderTheFoldersKindOfName()
        {
            var body = Audio("ID3 pretend audio bytes");
            var downloader = Downloader(_ => Response(body, "audio/mpeg", body.Length));
            var entry = new PodcastFeedEpisode
            {
                Title = "SCP-4004: “A Dream Come True”",
                EnclosureUrl = "https://example.invalid/audio/default.mp3?aid=rss",
                PublishedAt = new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc)
            };

            var path = await downloader.DownloadAsync(entry, _folder, PodcastFileNameStyle.Dated, TestContext.Current.CancellationToken);

            Assert.Equal(Path.Combine(_folder, "2026-07-02 - SCP-4004： “A Dream Come True”.mp3"), path);
            Assert.Equal(body, await File.ReadAllBytesAsync(path!, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(_folder, ".*"));
        }

        [Fact]
        public async Task AShortArrivalLeavesNothingBehind()
        {
            var body = Encoding.ASCII.GetBytes("only half");
            var downloader = Downloader(_ => Response(body, "audio/mpeg", body.Length * 2));
            var entry = new PodcastFeedEpisode { Title = "Cut off", EnclosureUrl = "https://example.invalid/cut.mp3" };

            var path = await downloader.DownloadAsync(entry, _folder, PodcastFileNameStyle.Plain, TestContext.Current.CancellationToken);

            Assert.Null(path);
            Assert.Empty(Directory.GetFiles(_folder));
        }

        [Fact]
        public async Task AFailedRequestLeavesNothingBehind()
        {
            var downloader = Downloader(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
            var entry = new PodcastFeedEpisode { Title = "Gone", EnclosureUrl = "https://example.invalid/gone.mp3" };

            Assert.Null(await downloader.DownloadAsync(entry, _folder, PodcastFileNameStyle.Plain, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(_folder));
        }

        [Fact]
        public async Task AnEpisodeAlreadyThereIsNotFetchedAgain()
        {
            var existing = Path.Combine(_folder, "Already.mp3");
            await File.WriteAllTextAsync(existing, new string('x', (int)PodcastFetcher.SmallestEpisodeBytes), TestContext.Current.CancellationToken);
            var asked = 0;
            var downloader = Downloader(_ =>
            {
                asked++;
                return Response(Encoding.ASCII.GetBytes("new"), "audio/mpeg", 3);
            });
            var entry = new PodcastFeedEpisode { Title = "Already", EnclosureUrl = "https://example.invalid/already.mp3" };

            var path = await downloader.DownloadAsync(entry, _folder, PodcastFileNameStyle.Plain, TestContext.Current.CancellationToken);

            Assert.Equal(existing, path);
            Assert.Equal(PodcastFetcher.SmallestEpisodeBytes, new FileInfo(existing).Length);
            Assert.Equal(1, asked);
        }

        /// <summary>An empty file, or an error page saved under the name, is not the episode and is replaced.</summary>
        [Fact]
        public async Task AStubUnderTheNameIsReplaced()
        {
            var stub = Path.Combine(_folder, "Stub.mp3");
            await File.WriteAllTextAsync(stub, "<html>not found</html>", TestContext.Current.CancellationToken);
            var body = Audio("real audio at last");
            var downloader = Downloader(_ => Response(body, "audio/mpeg", body.Length));
            var entry = new PodcastFeedEpisode { Title = "Stub", EnclosureUrl = "https://example.invalid/stub.mp3" };

            var path = await downloader.DownloadAsync(entry, _folder, PodcastFileNameStyle.Plain, TestContext.Current.CancellationToken);

            Assert.Equal(stub, path);
            Assert.Equal(body, await File.ReadAllBytesAsync(stub, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task TheExtensionFollowsTheContentTypeWhenTheAddressHasNone()
        {
            var body = Audio("m4a bytes");
            var downloader = Downloader(_ => Response(body, "audio/mp4", body.Length));
            var entry = new PodcastFeedEpisode { Title = "Typed", EnclosureUrl = "https://example.invalid/download?id=7" };

            var path = await downloader.DownloadAsync(entry, _folder, PodcastFileNameStyle.Plain, TestContext.Current.CancellationToken);

            Assert.Equal(Path.Combine(_folder, "Typed.m4a"), path);
        }

        [Fact]
        public async Task NoAddressIsNoDownload()
        {
            var downloader = Downloader(_ => throw new InvalidOperationException("must not be asked"));

            Assert.Null(await downloader.DownloadAsync(new PodcastFeedEpisode { Title = "Silent" }, _folder, PodcastFileNameStyle.Plain, TestContext.Current.CancellationToken));
        }

        [Fact]
        public void ThePartNameIsHiddenAndMarked()
        {
            Assert.Equal(".Episode.mp3.part", PodcastDownloader.PartName("Episode.mp3"));
        }

        /// <summary>A host that answers an episode's address with a page is a failure, whatever the page's size.</summary>
        [Theory]
        [InlineData("text/html")]
        [InlineData("text/plain")]
        [InlineData("application/json")]
        [InlineData("application/xml")]
        public async Task APageInPlaceOfAudioIsRefused(string contentType)
        {
            var body = Encoding.ASCII.GetBytes("<html>" + new string('x', 40000) + "</html>");
            var downloader = Downloader(_ => Response(body, contentType, body.Length));
            var entry = new PodcastFeedEpisode { Title = "Paged", EnclosureUrl = "https://example.invalid/paged.mp3" };

            var result = await downloader.FetchAsync(entry, _folder, PodcastFileNameStyle.Plain, null, TestContext.Current.CancellationToken);

            Assert.Null(result.Path);
            Assert.False(result.Gone);
            Assert.Contains(contentType, result.Error, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(_folder));
        }

        /// <summary>Markup served as audio is still markup: an error page behind a CDN that labels everything audio.</summary>
        [Fact]
        public async Task MarkupServedAsAudioIsRefused()
        {
            var body = Encoding.UTF8.GetBytes("\uFEFF\r\n  <!DOCTYPE html><html>" + new string('x', 40000) + "</html>");
            var downloader = Downloader(_ => Response(body, "audio/mpeg", body.Length));
            var entry = new PodcastFeedEpisode { Title = "Disguised", EnclosureUrl = "https://example.invalid/disguised.mp3" };

            var result = await downloader.FetchAsync(entry, _folder, PodcastFileNameStyle.Plain, null, TestContext.Current.CancellationToken);

            Assert.Null(result.Path);
            Assert.Contains("web page", result.Error, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(4500)]
        public async Task TooFewBytesToBeAnEpisodeAreRefused(int bytes)
        {
            var body = Enumerable.Repeat((byte)'A', bytes).ToArray();
            var downloader = Downloader(_ => Response(body, "audio/mpeg", body.Length));
            var entry = new PodcastFeedEpisode { Title = "Thin", EnclosureUrl = "https://example.invalid/thin.mp3" };

            var result = await downloader.FetchAsync(entry, _folder, PodcastFileNameStyle.Plain, null, TestContext.Current.CancellationToken);

            Assert.Null(result.Path);
            Assert.Contains("too few", result.Error, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
        }

        /// <summary>A 404 or 410 is an address that will not come back; a 500 might.</summary>
        [Theory]
        [InlineData(HttpStatusCode.NotFound, true)]
        [InlineData(HttpStatusCode.Gone, true)]
        [InlineData(HttpStatusCode.InternalServerError, false)]
        [InlineData(HttpStatusCode.Forbidden, false)]
        public async Task AnAddressThatIsGoneSaysSo(HttpStatusCode status, bool gone)
        {
            var downloader = Downloader(_ => new HttpResponseMessage(status));
            var entry = new PodcastFeedEpisode { Title = "Dropped", EnclosureUrl = "https://example.invalid/dropped.mp3" };

            var result = await downloader.FetchAsync(entry, _folder, PodcastFileNameStyle.Plain, null, TestContext.Current.CancellationToken);

            Assert.Null(result.Path);
            Assert.Equal(gone, result.Gone);
            Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Error, StringComparison.Ordinal);
        }

        /// <summary>Two entries whose titles come out as one file name get two files, the second dated.</summary>
        [Fact]
        public async Task AnotherEntrysFileIsNotTakenForThisOne()
        {
            var first = Audio("A");
            var downloader = Downloader(_ => Response(first, "audio/mpeg", first.Length));
            var one = new PodcastFeedEpisode { Title = "Part 1: Story", EnclosureUrl = "https://example.invalid/1.mp3", PublishedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc) };
            var two = new PodcastFeedEpisode { Title = "Part 1? Story", EnclosureUrl = "https://example.invalid/2.mp3", PublishedAt = new DateTime(2026, 9, 8, 0, 0, 0, DateTimeKind.Utc) };
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var firstResult = await downloader.FetchAsync(one, _folder, PodcastFileNameStyle.Underscored, taken, TestContext.Current.CancellationToken);
            taken.Add(Path.GetFileNameWithoutExtension(firstResult.Path!));
            var second = Audio("B");
            downloader = Downloader(_ => Response(second, "audio/mpeg", second.Length));
            var secondResult = await downloader.FetchAsync(two, _folder, PodcastFileNameStyle.Underscored, taken, TestContext.Current.CancellationToken);

            Assert.Equal(Path.Combine(_folder, "Part 1_ Story.mp3"), firstResult.Path);
            Assert.Equal(Path.Combine(_folder, "Part 1_ Story (2026-09-08).mp3"), secondResult.Path);
            Assert.Equal(2, Directory.GetFiles(_folder).Length);
            Assert.Equal(first, await File.ReadAllBytesAsync(firstResult.Path!, TestContext.Current.CancellationToken));
            Assert.Equal(second, await File.ReadAllBytesAsync(secondResult.Path!, TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("text/html; charset=utf-8", true)]
        [InlineData("application/json", true)]
        [InlineData("audio/mpeg", false)]
        [InlineData("application/octet-stream", false)]
        [InlineData(null, false)]
        public void OnlyPagesAndDocumentsAreNotAudio(string? contentType, bool expected)
        {
            Assert.Equal(expected, PodcastDownloader.IsNotAudio(contentType?.Split(';')[0]));
        }

        [Fact]
        public void MarkupIsToldByItsFirstCharacter()
        {
            Assert.True(PodcastDownloader.LooksLikeMarkup("<!DOCTYPE html>"u8));
            Assert.True(PodcastDownloader.LooksLikeMarkup("\n\t <rss>"u8));
            Assert.True(PodcastDownloader.LooksLikeMarkup(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'<' }));
            Assert.False(PodcastDownloader.LooksLikeMarkup("ID3\u0004"u8));
            Assert.False(PodcastDownloader.LooksLikeMarkup(new byte[] { 0xFF, 0xFB, 0x90 }));
            Assert.False(PodcastDownloader.LooksLikeMarkup(ReadOnlySpan<byte>.Empty));
        }

        /// <summary>Audio bytes long enough to be an episode: the marker, then padding past the smallest size.</summary>
        private static byte[] Audio(string marker)
        {
            return Encoding.ASCII.GetBytes(marker + new string('x', (int)PodcastFetcher.SmallestEpisodeBytes));
        }

        private static HttpResponseMessage Response(byte[] body, string contentType, long promisedLength)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            response.Content.Headers.ContentLength = promisedLength;
            return response;
        }

        private static PodcastDownloader Downloader(Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            return new PodcastDownloader(new StubFactory(answer), NullLogger<PodcastDownloader>.Instance);
        }

        private sealed class StubFactory : IHttpClientFactory
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;

            public StubFactory(Func<HttpRequestMessage, HttpResponseMessage> answer)
            {
                _answer = answer;
            }

            public HttpClient CreateClient(string name)
            {
                return new HttpClient(new StubHandler(_answer));
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer)
            {
                _answer = answer;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var response = _answer(request);
                response.RequestMessage = request;
                return Task.FromResult(response);
            }
        }
    }
}

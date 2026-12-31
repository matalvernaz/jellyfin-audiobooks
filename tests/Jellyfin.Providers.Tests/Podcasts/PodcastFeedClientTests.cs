using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A feed's address as the logs show it: a donor feed's token never.
    /// </summary>
    public class PodcastFeedClientTests
    {
        private const string Token = "s3cretT0kenValue";

        [Theory]
        [InlineData("https://donor.example.invalid/feeds/f8ad43c77b06/boco.rss", "https://donor.example.invalid")]
        [InlineData("https://feeds.simplecast.com/ZL7iUDiH", "https://feeds.simplecast.com")]
        [InlineData("https://www.patreon.com/rss/rustyquill?auth=secret", "https://www.patreon.com")]
        [InlineData("https://example.invalid/", "https://example.invalid")]
        public void OnlyTheOriginAndALabelAreShown(string url, string origin)
        {
            var shown = PodcastFeedClient.Describe(url);

            Assert.StartsWith(origin + " (feed ", shown, StringComparison.Ordinal);
            Assert.Matches(@" \(feed [0-9a-f]{6}\)$", shown);
        }

        [Theory]
        [InlineData("not an address", "(not a web address)")]
        [InlineData("", "")]
        public void WhatIsNotAnAddressSaysSo(string url, string shown)
        {
            Assert.Equal(shown, PodcastFeedClient.Describe(url));
        }

        /// <summary>
        /// A token is a password wherever it sits: the last part of the path, a
        /// dotted one, one with a file extension, a JWT-shaped one, the query.
        /// None of it is printed.
        /// </summary>
        [Theory]
        [InlineData("https://host.invalid/feed/" + Token)]
        [InlineData("https://host.invalid/feed/abc." + Token)]
        [InlineData("https://host.invalid/feed/" + Token + ".rss")]
        [InlineData("https://host.invalid/feed/eyJhbGciOi." + Token + ".sig")]
        [InlineData("https://host.invalid/rss?auth=" + Token)]
        public void ATokenAnywhereInTheAddressIsNeverShown(string url)
        {
            Assert.DoesNotContain(Token, PodcastFeedClient.Describe(url), StringComparison.Ordinal);
        }

        [Fact]
        public async Task AFeedThatAnswersAnErrorLeavesNoTokenInTheLog()
        {
            var log = new ListLogger();
            var client = Client(log, _ => new HttpResponseMessage(HttpStatusCode.NotFound));

            Assert.Null(await client.GetAsync("https://host.invalid/feed/answers-404/" + Token, TestContext.Current.CancellationToken));

            Assert.NotEmpty(log.Lines);
            Assert.All(log.Lines, line => Assert.DoesNotContain(Token, line, StringComparison.Ordinal));
            Assert.Contains(log.Lines, line => line.Contains("answered 404", StringComparison.Ordinal));
        }

        [Fact]
        public async Task AFeedThatIsNotXmlLeavesNoTokenInTheLog()
        {
            var log = new ListLogger();
            var client = Client(log, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<rss><channel><title>broken", Encoding.UTF8, "application/rss+xml") });

            Assert.Null(await client.GetAsync("https://host.invalid/feed/not-xml/" + Token + ".rss", TestContext.Current.CancellationToken));

            Assert.NotEmpty(log.Lines);
            Assert.All(log.Lines, line => Assert.DoesNotContain(Token, line, StringComparison.Ordinal));
            Assert.Contains(log.Lines, line => line.Contains("XmlException (line", StringComparison.Ordinal));
        }

        /// <summary>An exception's own words can carry the address; they are never printed.</summary>
        [Fact]
        public async Task AnExceptionThatNamesTheAddressLeavesNoTokenInTheLog()
        {
            // Its own address: the client remembers a failed one for two minutes
            // in a cache every test shares, and would answer from it without a
            // read, and without the line this test is about.
            var url = "https://host.invalid/feed/names-the-address/" + Token;
            var log = new ListLogger();
            var client = Client(log, _ => throw new HttpRequestException("No route to " + url, null, HttpStatusCode.BadGateway));

            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));

            Assert.NotEmpty(log.Lines);
            Assert.All(log.Lines, line => Assert.DoesNotContain(Token, line, StringComparison.Ordinal));
            Assert.True(
                log.Lines.Any(line => line.Contains("HttpRequestException (502)", StringComparison.Ordinal)),
                string.Join("\n", log.Lines));
        }

        private static PodcastFeedClient Client(ListLogger log, Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            var http = new Mock<IHttpClientFactory>();
            http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Host(answer), true));
            return new PodcastFeedClient(http.Object, log);
        }

        /// <summary>A logger that keeps every line it is given, with the exception's words if one is attached.</summary>
        private sealed class ListLogger : ILogger<PodcastFeedClient>
        {
            public List<string> Lines { get; } = new();

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                Lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " | " + exception));
            }
        }

        private sealed class Host : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;

            public Host(Func<HttpRequestMessage, HttpResponseMessage> answer)
            {
                _answer = answer;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(_answer(request));
        }
    }
}

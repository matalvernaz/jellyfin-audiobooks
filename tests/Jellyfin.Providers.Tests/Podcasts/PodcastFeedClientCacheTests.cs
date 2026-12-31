using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// A feed that cannot be read costs one wait per two minutes, not one per request:
    /// every listener's app asks for a podcast's episode list every few seconds while
    /// something it asked for is coming (2026-10-09).
    /// </summary>
    public class PodcastFeedClientCacheTests
    {
        private const string Rss = "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Feedtest</title>"
            + "<item><title>One</title><guid>g1</guid><enclosure url=\"https://audio.example.invalid/1.mp3\" type=\"audio/mpeg\" length=\"2000000\"/></item>"
            + "</channel></rss>";

        private static string Url() => "https://feeds.example.invalid/" + Guid.NewGuid().ToString("N") + ".xml";

        private static PodcastFeedClient Client(Host host, Clock clock)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(host, false));
            return new PodcastFeedClient(factory.Object, NullLogger<PodcastFeedClient>.Instance, clock);
        }

        private static HttpResponseMessage Feed() => new(HttpStatusCode.OK) { Content = new StringContent(Rss, Encoding.UTF8, "application/rss+xml") };

        [Fact]
        public async Task AFeedThatAnsweredWithAnErrorIsNotAskedAgainForTwoMinutes()
        {
            using var host = new Host(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            var clock = new Clock();
            var client = Client(host, clock);
            var url = Url();

            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));
            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));
            clock.Advance(TimeSpan.FromSeconds(119));
            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));
            Assert.Equal(1, host.Calls);

            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));
            Assert.Equal(2, host.Calls);
        }

        [Fact]
        public async Task AHostThatCannotBeReachedIsNotAskedAgainForTwoMinutes()
        {
            using var host = new Host(_ => throw new HttpRequestException("No route to host"));
            var clock = new Clock();
            var client = Client(host, clock);
            var url = Url();

            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));
            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));

            Assert.Equal(1, host.Calls);
        }

        [Fact]
        public async Task AFeedReadAfterAFailureIsRememberedAndTheFailureForgotten()
        {
            var answers = 0;
            using var host = new Host(_ => Task.FromResult(Interlocked.Increment(ref answers) == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Feed()));
            var clock = new Clock();
            var client = Client(host, clock);
            var url = Url();

            Assert.Null(await client.GetAsync(url, TestContext.Current.CancellationToken));
            clock.Advance(TimeSpan.FromMinutes(3));
            Assert.NotNull(await client.GetAsync(url, TestContext.Current.CancellationToken));
            clock.Advance(TimeSpan.FromMinutes(9));
            Assert.NotNull(await client.GetAsync(url, TestContext.Current.CancellationToken));

            Assert.Equal(2, host.Calls);
        }

        [Fact]
        public async Task RequestsArrivingWhileAFeedIsBeingReadWaitForThatRead()
        {
            var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = new Host(_ => gate.Task);
            var client = Client(host, new Clock());
            var url = Url();

            var first = client.GetAsync(url, TestContext.Current.CancellationToken);
            var second = client.GetAsync(url, TestContext.Current.CancellationToken);
            var third = client.GetAsync(url, TestContext.Current.CancellationToken);
            for (var wait = 0; wait < 200 && host.Calls == 0; wait++)
            {
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            gate.SetResult(Feed());
            var feeds = await Task.WhenAll(first, second, third);

            Assert.Equal(1, host.Calls);
            Assert.All(feeds, feed => Assert.Same(feeds[0], feed));
            Assert.NotNull(feeds[0]);
        }

        [Fact]
        public async Task ACallerThatStopsWaitingIsNotRememberedAsAFailure()
        {
            var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = new Host(_ => gate.Task);
            var client = Client(host, new Clock());
            var url = Url();
            using var impatient = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            var waiting = client.GetAsync(url, impatient.Token);
            for (var wait = 0; wait < 200 && host.Calls == 0; wait++)
            {
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            await impatient.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            gate.SetResult(Feed());

            Assert.NotNull(await client.GetAsync(url, TestContext.Current.CancellationToken));
            Assert.Equal(1, host.Calls);
        }

        /// <summary>A clock the test moves by hand.</summary>
        private sealed class Clock : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => _now;

            public void Advance(TimeSpan by) => _now += by;
        }

        /// <summary>A feed host that counts what it is asked and answers as the test says.</summary>
        private sealed class Host : HttpMessageHandler
        {
            private readonly Func<int, Task<HttpResponseMessage>> _answer;
            private int _calls;

            public Host(Func<int, Task<HttpResponseMessage>> answer)
            {
                _answer = answer;
            }

            public int Calls => Volatile.Read(ref _calls);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var call = Interlocked.Increment(ref _calls);
                return await _answer(call).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// One notification to one device, against a fake of Apple's push service: the request Apple expects, and which
    /// answers drop the device (410; 400 BadDeviceToken) and which only fail this send (DeviceTokenNotForTopic among them:
    /// a wrong topic gets it for every device alike).
    /// </summary>
    public sealed class ApnsClientTests : IDisposable
    {
        private const string Device = "a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90";

        private const string Payload = "{\"aps\":{\"alert\":{\"title\":\"Show\",\"body\":\"Episode\"}}}";

        private readonly FakeApns _apple = new();
        private readonly ManualClock _clock = new(new DateTime(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc));
        private readonly ApnsToken _token;

        public ApnsClientTests()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            _token = ApnsToken.FromPem(key.ExportPkcs8PrivateKeyPem(), "KEYID12345", "TEAMID1234");
        }

        public void Dispose()
        {
            _token.Dispose();
            _apple.Dispose();
        }

        private ApnsClient Client(ApnsSettings? settings = null, TimeSpan? timeout = null)
        {
            var http = new Mock<IHttpClientFactory>();
            http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_apple, false));
            return new ApnsClient(http.Object, settings ?? new ApnsSettings(), _token, _clock, NullLogger.Instance, timeout ?? TimeSpan.FromSeconds(15));
        }

        [Fact]
        public async Task TheRequestIsWhatAppleExpects()
        {
            var result = await Client().SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(ApnsOutcome.Sent, result.Outcome);
            var request = Assert.Single(_apple.Requests);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(new Uri("https://api.push.apple.com/3/device/" + Device), request.Uri);
            Assert.Equal(HttpVersion.Version20, request.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionExact, request.Policy);
            Assert.Equal("ca.cobd.echofin", request.Headers["apns-topic"]);
            Assert.Equal("alert", request.Headers["apns-push-type"]);
            Assert.Equal("10", request.Headers["apns-priority"]);
            Assert.Equal(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), request.Headers["apns-expiration"]);
            Assert.Equal(_token.Current(_clock.GetUtcNow().UtcDateTime), request.Bearer);
            Assert.Equal("application/json", request.ContentType);
            Assert.Equal(Payload, request.Body);
        }

        [Fact]
        public async Task ASandboxDeviceGoesToTheSandboxAndAStandInTakesEverything()
        {
            await Client().SendAsync(Device, "sandbox", Payload, TestContext.Current.CancellationToken);
            var standIn = new ApnsSettings { TestEndpoint = new Uri("http://jf-fake-apns:8443") };
            await Client(standIn).SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);
            await Client(standIn).SendAsync(Device, "sandbox", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(
                new[] { "https://api.sandbox.push.apple.com/3/device/" + Device, "http://jf-fake-apns:8443/3/device/" + Device, "http://jf-fake-apns:8443/3/device/" + Device },
                _apple.Requests.Select(request => request.Uri.ToString()));
        }

        [Theory]
        [InlineData(HttpStatusCode.Gone, "Unregistered", ApnsOutcome.Dropped)]
        [InlineData(HttpStatusCode.BadRequest, "BadDeviceToken", ApnsOutcome.Dropped)]
        [InlineData(HttpStatusCode.BadRequest, "DeviceTokenNotForTopic", ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.BadRequest, "BadTopic", ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.BadRequest, "PayloadTooLarge", ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.BadRequest, null, ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.TooManyRequests, "TooManyRequests", ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.InternalServerError, "InternalServerError", ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable", ApnsOutcome.Failed)]
        [InlineData(HttpStatusCode.Forbidden, "MissingProviderToken", ApnsOutcome.Failed)]
        public async Task OnlyApplesWordThatATokenIsNoGoodDropsTheDevice(HttpStatusCode status, string? reason, ApnsOutcome expected)
        {
            _apple.Answers[Device] = _ => FakeApns.Answer(status, reason);

            var result = await Client().SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(expected, result.Outcome);
            Assert.Equal((int)status, result.Status);
            Assert.Single(_apple.Requests);
        }

        /// <summary>
        /// A 410 says when Apple found the token no good, which decides whether a device that registered since is kept;
        /// a timestamp that is not a moment is no moment.
        /// </summary>
        [Fact]
        public async Task AGoneAnswerSaysWhenTheTokenWent()
        {
            _apple.GoneSince = new DateTimeOffset(2026, 10, 8, 7, 30, 0, TimeSpan.Zero);
            _apple.Answers[Device] = _ => FakeApns.Answer(HttpStatusCode.Gone, "Unregistered");

            var gone = await Client().SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(ApnsOutcome.Dropped, gone.Outcome);
            Assert.Equal(new DateTime(2026, 10, 8, 7, 30, 0, DateTimeKind.Utc), gone.InvalidSince);
            Assert.Equal(DateTimeKind.Utc, gone.InvalidSince!.Value.Kind);

            _apple.Answers[Device] = _ => FakeApns.Answer(HttpStatusCode.BadRequest, "BadDeviceToken");
            Assert.Null((await Client().SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken)).InvalidSince);
        }

        [Fact]
        public async Task NoAnswerIsAFailureAfterTheWaitNotAHang()
        {
            _apple.Answers[Device] = _ => null;
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var result = await Client(timeout: TimeSpan.FromMilliseconds(300)).SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(ApnsOutcome.Failed, result.Outcome);
            Assert.Null(result.Status);
            Assert.StartsWith("no answer within", result.Reason, StringComparison.Ordinal);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
        }

        [Fact]
        public async Task TheCallerGivingUpIsNotSwallowed()
        {
            _apple.Answers[Device] = _ => null;
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().SendAsync(Device, "production", Payload, cancel.Token));
        }

        [Fact]
        public async Task AnExpiredServerTokenIsReplacedAndTheSendTriedOnceMore()
        {
            var refused = _token.Current(_clock.GetUtcNow().UtcDateTime);
            _clock.Advance(TimeSpan.FromMinutes(25));
            _apple.Answers[Device] = request => request.Bearer == refused ? FakeApns.Answer(HttpStatusCode.Forbidden, "ExpiredProviderToken") : FakeApns.Answer(HttpStatusCode.OK);

            var result = await Client().SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(ApnsOutcome.Sent, result.Outcome);
            Assert.Equal(2, _apple.Requests.Count);
            Assert.NotEqual(refused, _apple.For(Device)[1].Bearer);
        }

        /// <summary>Under 20 minutes old, a refused token is kept: Apple refuses replacements that often (TooManyProviderTokenUpdates).</summary>
        [Fact]
        public async Task AYoungServerTokenRefusedIsNotReplacedAndTheSendFails()
        {
            _apple.Answers[Device] = _ => FakeApns.Answer(HttpStatusCode.Forbidden, "InvalidProviderToken");

            var result = await Client().SendAsync(Device, "production", Payload, TestContext.Current.CancellationToken);

            Assert.Equal(ApnsOutcome.Failed, result.Outcome);
            Assert.Single(_apple.Requests);
        }

        [Fact]
        public void ALogShowsOnlyATokensLastSixCharacters()
        {
            Assert.Equal("...7e8f90", ApnsClient.Tail(Device));
            Assert.Equal("...", ApnsClient.Tail("abc"));
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Apple's push service as a test sees it, with its awkward answers: 410 for a token whose app is gone, 400 BadDeviceToken
    /// for a sandbox token sent to production (and the reverse), 400 DeviceTokenNotForTopic, 403 ExpiredProviderToken for a
    /// server token Apple will no longer take, 429 and 503 when busy, and no answer at all.
    /// </summary>
    /// <remarks>
    /// A device's answer is set per token in <see cref="Answers"/>; anything unset is accepted (200 with an apns-id).
    /// Every request is recorded as it arrived, the body read before the answer.
    /// </remarks>
    internal sealed class FakeApns : HttpMessageHandler
    {
        /// <summary>Gets each device token's answer: a status and Apple's reason, or null for no answer until the caller gives up.</summary>
        public ConcurrentDictionary<string, Func<FakeApnsRequest, (HttpStatusCode Status, string? Reason)?>> Answers { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Gets or sets the moment a 410 says the token stopped being good. Apple's is after the app last registered (it
        /// went after that), so by default a day after the tests' clocks start.
        /// </summary>
        public DateTimeOffset GoneSince { get; set; } = new(2026, 10, 10, 0, 0, 0, TimeSpan.Zero);

        /// <summary>Gets every request, as it arrived.</summary>
        public ConcurrentQueue<FakeApnsRequest> Requests { get; } = new();

        /// <summary>Gets the requests for one device token.</summary>
        public IReadOnlyList<FakeApnsRequest> For(string token) => Requests.Where(request => request.Token == token).ToList();

        public static (HttpStatusCode, string?)? Answer(HttpStatusCode status, string? reason = null) => (status, reason);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var path = request.RequestUri!.AbsolutePath;
            var token = path.StartsWith("/3/device/", StringComparison.Ordinal) ? path["/3/device/".Length..] : string.Empty;
            var seen = new FakeApnsRequest(
                request.Method,
                request.RequestUri,
                request.Version,
                request.VersionPolicy,
                token,
                request.Headers.ToDictionary(header => header.Key.ToLowerInvariant(), header => string.Join(",", header.Value)),
                request.Content?.Headers.ContentType?.MediaType,
                body);
            Requests.Enqueue(seen);

            (HttpStatusCode Status, string? Reason)? answer = Answers.TryGetValue(token, out var rule) ? rule(seen) : (HttpStatusCode.OK, null);
            if (answer is null)
            {
                // Accepted, never answered: only the caller's patience ends it.
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            var (status, reason) = answer!.Value;
            var response = new HttpResponseMessage(status) { RequestMessage = request, Version = HttpVersion.Version20 };
            response.Headers.TryAddWithoutValidation("apns-id", Guid.NewGuid().ToString());
            if (reason is not null)
            {
                response.Content = new StringContent("{\"reason\":\"" + reason + "\"" + (status == HttpStatusCode.Gone ? ",\"timestamp\":" + GoneSince.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty) + "}", Encoding.UTF8, "application/json");
            }

            return response;
        }
    }
}

using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Sends one notification to one device through Apple's push service (HTTP/2, token authentication).
    /// </summary>
    /// <remarks>
    /// A device's token is dropped only on Apple's word that it is no good: 410
    /// Unregistered, or 400 BadDeviceToken. Anything else (DeviceTokenNotForTopic,
    /// a timeout, 429, 5xx, the server's own token refused) fails this one send and
    /// keeps the device. A refused server token is replaced once and the send tried
    /// again, when <see cref="ApnsToken"/> allows a replacement yet.
    /// </remarks>
    public sealed class ApnsClient
    {
        /// <summary>
        /// One past the last millisecond a date can hold, so a nonsense timestamp from Apple is ignored rather than thrown on.
        /// </summary>
        private const long LatestMilliseconds = 253402300800000;

        /// <summary>
        /// How long one request may take before it counts as failed.
        /// </summary>
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// How long Apple keeps trying a phone that is off or out of reach.
        /// </summary>
        public static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ApnsSettings _settings;
        private readonly ApnsToken _token;
        private readonly TimeProvider _time;
        private readonly ILogger _logger;
        private readonly TimeSpan _requestTimeout;

        /// <summary>
        /// Initializes a new instance of the <see cref="ApnsClient"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="settings">Where to send and the topic.</param>
        /// <param name="token">The server's token maker.</param>
        /// <param name="time">The clock.</param>
        /// <param name="logger">The logger.</param>
        public ApnsClient(IHttpClientFactory httpClientFactory, ApnsSettings settings, ApnsToken token, TimeProvider time, ILogger logger)
            : this(httpClientFactory, settings, token, time, logger, RequestTimeout)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ApnsClient"/> class with its own patience, for tests.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="settings">Where to send and the topic.</param>
        /// <param name="token">The server's token maker.</param>
        /// <param name="time">The clock.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="requestTimeout">How long one request may take.</param>
        internal ApnsClient(IHttpClientFactory httpClientFactory, ApnsSettings settings, ApnsToken token, TimeProvider time, ILogger logger, TimeSpan requestTimeout)
        {
            _httpClientFactory = httpClientFactory;
            _settings = settings;
            _token = token;
            _time = time;
            _logger = logger;
            _requestTimeout = requestTimeout;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        /// <summary>
        /// The end of a device token, enough to tell devices apart in a log and too little to use.
        /// </summary>
        /// <param name="token">The token.</param>
        /// <returns>Its last six characters.</returns>
        public static string Tail(string? token) => token is { Length: > 6 } ? "..." + token[^6..] : "...";

        /// <summary>
        /// Whether Apple's answer means the device's token is no good any more.
        /// </summary>
        /// <remarks>
        /// 410 and BadDeviceToken are about the device. DeviceTokenNotForTopic only
        /// fails: a wrong topic setting gets it for every device alike, and dropping
        /// on it would empty the registry on the first send (review 2026-10-29).
        /// </remarks>
        /// <param name="status">The HTTP status.</param>
        /// <param name="reason">Apple's reason, or null.</param>
        /// <returns>The outcome.</returns>
        public static ApnsOutcome Classify(int status, string? reason)
        {
            if (status is >= 200 and < 300)
            {
                return ApnsOutcome.Sent;
            }

            return status == (int)HttpStatusCode.Gone
                || (status == (int)HttpStatusCode.BadRequest && reason == "BadDeviceToken")
                ? ApnsOutcome.Dropped
                : ApnsOutcome.Failed;
        }

        /// <summary>
        /// Sends one notification to one device.
        /// </summary>
        /// <param name="deviceToken">The device's token, hexadecimal.</param>
        /// <param name="environment">The device's environment: "production" or "sandbox".</param>
        /// <param name="payload">The notification, as Apple's JSON.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>What became of it.</returns>
        public Task<ApnsResult> SendAsync(string deviceToken, string environment, string payload, CancellationToken cancellationToken)
        {
            return SendAsync(deviceToken, environment, payload, false, cancellationToken);
        }

        /// <summary>
        /// Sends one notification to one device, shown and heard, or a silent one that only wakes the app.
        /// </summary>
        /// <remarks>
        /// A silent one is Apple's background notification: push type background at priority 5, as Apple requires for
        /// a payload with content-available and nothing to show (a background one at 10 is refused).
        /// </remarks>
        /// <param name="deviceToken">The device's token, hexadecimal.</param>
        /// <param name="environment">The device's environment: "production" or "sandbox".</param>
        /// <param name="payload">The notification, as Apple's JSON.</param>
        /// <param name="background">True for a silent one.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>What became of it.</returns>
        public async Task<ApnsResult> SendAsync(string deviceToken, string environment, string payload, bool background, CancellationToken cancellationToken)
        {
            var bearer = _token.Current(Now);
            var result = await SendOnceAsync(deviceToken, environment, payload, bearer, background, cancellationToken).ConfigureAwait(false);
            if (result.Status == (int)HttpStatusCode.Forbidden && result.Reason is "ExpiredProviderToken" or "InvalidProviderToken")
            {
                if (_token.Renew(bearer, Now))
                {
                    _logger.LogInformation("Apple refused the server's push token ({Reason}); sending again with a new one", result.Reason);
                    result = await SendOnceAsync(deviceToken, environment, payload, _token.Current(Now), background, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogWarning("Apple refused the server's push token ({Reason}); it is not replaced sooner than {Minutes} minutes after it was made", result.Reason, ApnsToken.ShortestLife.TotalMinutes);
                }
            }

            return result;
        }

        /// <summary>
        /// Apple's reason, and with a 410 the moment it says the token stopped being good (milliseconds since 1970).
        /// </summary>
        private static (string? Reason, DateTime? InvalidSince) Read(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (null, null);
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return (null, null);
                }

                var reason = root.TryGetProperty("reason", out var said) && said.ValueKind == JsonValueKind.String ? said.GetString() : null;
                DateTime? since = root.TryGetProperty("timestamp", out var stamp)
                    && stamp.ValueKind == JsonValueKind.Number
                    && stamp.TryGetInt64(out var milliseconds)
                    && milliseconds is > 0 and < LatestMilliseconds
                    ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime
                    : null;
                return (reason, since);
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        private async Task<ApnsResult> SendOnceAsync(string deviceToken, string environment, string payload, string bearer, bool background, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_settings.HostFor(environment), "/3/device/" + deviceToken))
            {
                // Apple speaks HTTP/2 only; over plain http (a rehearsal's stand-in) this is HTTP/2 with prior knowledge.
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("bearer", bearer);
            request.Headers.TryAddWithoutValidation("apns-topic", _settings.Topic);
            request.Headers.TryAddWithoutValidation("apns-push-type", background ? "background" : "alert");
            request.Headers.TryAddWithoutValidation("apns-priority", background ? "5" : "10");
            request.Headers.TryAddWithoutValidation("apns-expiration", new DateTimeOffset(Now.Add(KeptFor)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_requestTimeout);
            try
            {
                var client = _httpClientFactory.CreateClient(NamedClient.Apns);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    return new ApnsResult(ApnsOutcome.Sent, status, null);
                }

                var (reason, invalidSince) = Read(await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
                return new ApnsResult(Classify(status, reason), status, reason ?? response.ReasonPhrase, invalidSince);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new ApnsResult(ApnsOutcome.Failed, null, "no answer within " + _requestTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " s");
            }
            catch (HttpRequestException ex)
            {
                return new ApnsResult(ApnsOutcome.Failed, null, ex.Message);
            }
        }
    }
}

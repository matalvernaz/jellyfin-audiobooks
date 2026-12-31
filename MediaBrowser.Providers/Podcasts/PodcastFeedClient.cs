#nullable disable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Fetches and parses podcast feeds, remembering each for a few minutes.
    /// </summary>
    /// <remarks>
    /// The metadata provider and the image provider are asked about the same
    /// podcast within seconds of each other, and a feed can run to megabytes;
    /// the cache is what stops that being two downloads. It is static because
    /// each provider builds its own client, for the same reason the Audnexus
    /// providers do: providers are constructed by assembly scan, and a shared
    /// service would mean editing a startup file that changes upstream.
    /// A feed that could not be read is remembered too, for two minutes: a
    /// listener's app asks for a podcast's episode list every few seconds while
    /// something it asked for is on its way, and a host that does not answer
    /// would otherwise cost each of those requests the whole wait (2026-10-09).
    /// Requests for a feed already being read wait for that read rather than
    /// starting their own.
    /// </remarks>
    public class PodcastFeedClient
    {
        /// <summary>
        /// The most characters a transcript or chapter document may run to before it is refused as not one.
        /// </summary>
        private const int MostDocumentCharacters = 8 * 1024 * 1024;

        /// <summary>
        /// The most bytes a feed may run to before it is refused as not one: the largest real feeds are a few
        /// megabytes, and a feed is read whole into memory.
        /// </summary>
        private const long MostFeedBytes = 32L * 1024 * 1024;

        /// <summary>
        /// How long one feed fetch may take. A scan must not wait on a slow host.
        /// </summary>
        private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(20);

        /// <summary>
        /// How long a parsed feed is reused before it is fetched again.
        /// </summary>
        private static readonly TimeSpan _cacheLifetime = TimeSpan.FromMinutes(10);

        /// <summary>
        /// How long a feed that could not be read is answered as unreadable without being asked again.
        /// </summary>
        private static readonly TimeSpan _failureLifetime = TimeSpan.FromMinutes(2);

        private static readonly ConcurrentDictionary<string, (DateTime FetchedAt, PodcastFeed Feed)> _cache
            = new ConcurrentDictionary<string, (DateTime, PodcastFeed)>(StringComparer.Ordinal);

        private static readonly ConcurrentDictionary<string, DateTime> _failedAt
            = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);

        private static readonly Dictionary<string, Task<PodcastFeed>> _reading = new(StringComparer.Ordinal);

        private static readonly object _readingLock = new();

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<PodcastFeedClient> _logger;
        private readonly TimeProvider _time;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFeedClient"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="logger">The logger.</param>
        public PodcastFeedClient(IHttpClientFactory httpClientFactory, ILogger<PodcastFeedClient> logger)
            : this(httpClientFactory, logger, TimeProvider.System)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFeedClient"/> class with a clock of its own, for tests.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="time">The clock the caches are kept by.</param>
        internal PodcastFeedClient(IHttpClientFactory httpClientFactory, ILogger<PodcastFeedClient> logger, TimeProvider time)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _time = time;
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        /// <summary>
        /// Fetches one feed.
        /// </summary>
        /// <param name="url">The feed's address.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The feed, or null when it could not be fetched or read, now or in the last two minutes. Never throws for a bad feed.</returns>
        public async Task<PodcastFeed> GetAsync(string url, CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return null;
            }

            var now = Now;
            if (_cache.TryGetValue(url, out var cached) && now - cached.FetchedAt < _cacheLifetime)
            {
                return cached.Feed;
            }

            if (_failedAt.TryGetValue(url, out var failed) && now - failed < _failureLifetime)
            {
                _logger.LogDebug("Podcast feed {Url} could not be read at {Failed}; not asked again yet", Describe(url), failed);
                return null;
            }

            // The caller may stop waiting; the read goes on to its own deadline
            // and leaves its answer in the caches for whoever asks next.
            return await Shared(uri, url).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// A feed's address as a log may show it: its origin and a short label, nothing of its path or query.
        /// </summary>
        /// <param name="url">The address.</param>
        /// <returns>"https://host (feed a1b2c3)"; empty for none.</returns>
        /// <remarks>
        /// A donor or patron feed's address is a password, a token somewhere in
        /// the path or the query, and a log is read by more people, and kept
        /// longer, than the settings holding it. Until 2026-10-27 the last part
        /// of the path was shown, which is where a token sits as often as a
        /// file name does. The label is the first six hex characters of the
        /// address's SHA-256: the same address prints the same label, so one
        /// feed's lines can be followed, and two feeds on one host told apart.
        /// </remarks>
        public static string Describe(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return string.Empty;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return "(not a web address)";
            }

            return uri.Scheme + "://" + uri.Host + " (feed " + PodcastFeedUrls.Fingerprint(url) + ")";
        }

        /// <summary>
        /// Fetches a document a feed links to: a transcript or a chapter list.
        /// </summary>
        /// <param name="url">Its address.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Its text, or null when it could not be fetched or is too large to be one. Never throws for a bad document.</returns>
        public async Task<string> GetTextAsync(string url, CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return null;
            }

            var client = _httpClientFactory.CreateClient(NamedClient.Podcasts);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_requestTimeout);
            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogDebug("Podcast document {Url} answered {Status}", Describe(url), (int)response.StatusCode);
                    return null;
                }

                if (response.Content.Headers.ContentLength > MostDocumentCharacters)
                {
                    return null;
                }

                var text = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
                return text.Length > MostDocumentCharacters ? null : text;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                _logger.LogDebug("Podcast document {Url} could not be read: {Error}", Describe(url), Named(ex));
                return null;
            }
        }

        /// <summary>
        /// The read of a feed under way, or a new one; never two at once for one address.
        /// </summary>
        private Task<PodcastFeed> Shared(Uri uri, string url)
        {
            TaskCompletionSource<PodcastFeed> mine;
            lock (_readingLock)
            {
                if (_reading.TryGetValue(url, out var running))
                {
                    return running;
                }

                mine = new TaskCompletionSource<PodcastFeed>(TaskCreationOptions.RunContinuationsAsynchronously);
                _reading[url] = mine.Task;
            }

            _ = ReadAndShareAsync(mine, uri, url);
            return mine.Task;
        }

        private async Task ReadAndShareAsync(TaskCompletionSource<PodcastFeed> mine, Uri uri, string url)
        {
            PodcastFeed feed = null;
            try
            {
                feed = await ReadAsync(uri, url).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Nothing awaits this but the callers, and each of them is
                // promised a feed or null, never an exception. The exception is
                // named, not printed: its message can carry the address.
                _logger.LogWarning("Podcast feed {Url} could not be read: {Error} {Where}", Describe(url), Named(ex), ex.StackTrace);
                _failedAt[url] = Now;
            }
            finally
            {
                // Taken away before the answer is given, so a caller woken by it
                // that asks again finds the caches, not this finished read.
                lock (_readingLock)
                {
                    if (_reading.TryGetValue(url, out var stored) && ReferenceEquals(stored, mine.Task))
                    {
                        _reading.Remove(url);
                    }
                }

                mine.TrySetResult(feed);
            }
        }

        private async Task<PodcastFeed> ReadAsync(Uri uri, string url)
        {
            var client = _httpClientFactory.CreateClient(NamedClient.Podcasts);
            using var deadline = new CancellationTokenSource(_requestTimeout);

            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Podcast feed {Url} answered {Status}", Describe(url), (int)response.StatusCode);
                    _failedAt[url] = Now;
                    return null;
                }

                if (response.Content.Headers.ContentLength > MostFeedBytes)
                {
                    _logger.LogWarning("Podcast feed {Url} is larger than a feed may run to", Describe(url));
                    _failedAt[url] = Now;
                    return null;
                }

                var stream = new PodcastCappedStream(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false), MostFeedBytes);
                await using (stream.ConfigureAwait(false))
                {
                    var feed = PodcastFeedParser.Parse(stream);
                    _cache[url] = (Now, feed);
                    _failedAt.TryRemove(url, out _);
                    return feed;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or XmlException or FormatException or IOException)
            {
                _logger.LogWarning("Podcast feed {Url} could not be read: {Error}", Describe(url), Named(ex));
                _failedAt[url] = Now;
                return null;
            }
        }

        /// <summary>
        /// An exception as a log may name it: its type, and what it knows that is safe to print (an HTTP status, an XML position), never its message.
        /// </summary>
        /// <param name="ex">The exception.</param>
        /// <returns>"HttpRequestException (404)", "XmlException (line 3, position 7)", or the type's name.</returns>
        internal static string Named(Exception ex)
        {
            return ex switch
            {
                HttpRequestException { StatusCode: { } status } => "HttpRequestException (" + ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
                XmlException xml => "XmlException (line " + xml.LineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", position " + xml.LinePosition.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
                _ => ex.GetType().Name
            };
        }
    }
}

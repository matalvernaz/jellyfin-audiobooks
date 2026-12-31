using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Downloads one feed entry's audio into a podcast's folder, named the way the folder names files.
    /// </summary>
    /// <remarks>
    /// The bytes land in a dot-prefixed ".part" file the library never resolves, and
    /// take their final name only once every byte the server promised has arrived
    /// and the bytes look like audio: a host that answers an episode's address with
    /// an error page, a sign-in page or nothing at all is a failure to report, not
    /// a file to keep (twenty of one show's files were 4.5 KB HTML pages). A name
    /// already taken by another file in the folder is not reused either, so two
    /// entries whose titles differ only in punctuation get two files. The finished
    /// file is made group-writable and given the folder's owner, so the person
    /// whose folder it is can do with it what they can do with the files they put
    /// there themselves.
    /// </remarks>
    public sealed class PodcastDownloader
    {
        /// <summary>
        /// The size of the copy buffer.
        /// </summary>
        private const int BufferBytes = 1 << 20;

        /// <summary>
        /// How many bytes from the start of a file are looked at to tell a web page from audio.
        /// </summary>
        private const int SniffBytes = 64;

        /// <summary>
        /// How long one episode may take to arrive.
        /// </summary>
        private static readonly TimeSpan _downloadTimeout = TimeSpan.FromMinutes(30);

        /// <summary>
        /// How long the ownership change may take.
        /// </summary>
        private static readonly TimeSpan _chownTimeout = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Content types no episode comes as: a page, a feed, an error document.
        /// </summary>
        private static readonly string[] _notAudioTypes =
        {
            "text/", "application/xhtml+xml", "application/xml", "application/json", "application/problem+json", "application/rss+xml", "application/atom+xml",
        };

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<PodcastDownloader> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastDownloader"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="logger">The logger.</param>
        public PodcastDownloader(IHttpClientFactory httpClientFactory, ILogger<PodcastDownloader> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        /// <summary>
        /// Downloads an entry into a folder.
        /// </summary>
        /// <param name="entry">The feed entry.</param>
        /// <param name="folder">The podcast's folder.</param>
        /// <param name="style">How the folder names its files.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The file's path, or null when the download failed and nothing was left behind. An entry whose file already exists is not fetched again.</returns>
        public async Task<string?> DownloadAsync(PodcastFeedEpisode entry, string folder, PodcastFileNameStyle style, CancellationToken cancellationToken)
        {
            var result = await FetchAsync(entry, folder, style, null, cancellationToken).ConfigureAwait(false);
            return result.Path;
        }

        /// <summary>
        /// Downloads an entry into a folder, and says how it went.
        /// </summary>
        /// <param name="entry">The feed entry.</param>
        /// <param name="folder">The podcast's folder.</param>
        /// <param name="style">How the folder names its files.</param>
        /// <param name="takenStems">The names, without extension, of the files the folder already holds that are other entries; the new file is not given one of them. Null to let an existing file under the entry's name stand for it.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The outcome: the file's path, or what went wrong and whether a retry could help.</returns>
        public Task<PodcastDownloadResult> FetchAsync(PodcastFeedEpisode entry, string folder, PodcastFileNameStyle style, IReadOnlySet<string>? takenStems, CancellationToken cancellationToken)
        {
            return FetchAsync(entry, folder, style, takenStems, null, cancellationToken);
        }

        /// <summary>
        /// Downloads an entry into a folder under a name already chosen for it, and says how it went.
        /// </summary>
        /// <param name="entry">The feed entry.</param>
        /// <param name="folder">The folder to write into.</param>
        /// <param name="style">How the folder names its files, for when no name was chosen.</param>
        /// <param name="takenStems">The names, without extension, of the files the folder already holds that are other entries; the new file is not given one of them. Null to let an existing file under the entry's name stand for it.</param>
        /// <param name="stem">The file's name without its extension, as a route wrote it (see <see cref="PodcastFiling"/>), or null to name it by <paramref name="style"/>.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The outcome: the file's path, or what went wrong and whether a retry could help.</returns>
        public async Task<PodcastDownloadResult> FetchAsync(PodcastFeedEpisode entry, string folder, PodcastFileNameStyle style, IReadOnlySet<string>? takenStems, string? stem, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ArgumentException.ThrowIfNullOrWhiteSpace(folder);

            if (string.IsNullOrWhiteSpace(entry.EnclosureUrl) || !Uri.TryCreate(entry.EnclosureUrl, UriKind.Absolute, out var uri))
            {
                _logger.LogWarning("Entry {Title} has no usable audio address ({Url})", entry.Title, entry.EnclosureUrl);
                return Failed("The entry has no usable audio address.", gone: true);
            }

            var client = _httpClientFactory.CreateClient(NamedClient.Podcasts);
            client.Timeout = _downloadTimeout;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_downloadTimeout);

            string? partPath = null;
            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Entry {Title} could not be fetched: {Status} from {Url}", entry.Title, (int)response.StatusCode, uri);
                    var gone = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
                    return Failed(FormattableString.Invariant($"The audio address answered {(int)response.StatusCode}."), gone);
                }

                var contentType = response.Content.Headers.ContentType?.MediaType;
                if (IsNotAudio(contentType))
                {
                    _logger.LogWarning("Entry {Title} was answered with {ContentType}, not audio, from {Url}", entry.Title, contentType, uri);
                    return Failed(FormattableString.Invariant($"The audio address answered with {contentType}, not audio."), gone: false);
                }

                var landed = response.RequestMessage?.RequestUri?.ToString() ?? entry.EnclosureUrl;
                var extension = PodcastFileNames.ExtensionFor(landed, contentType);
                var fileName = string.IsNullOrWhiteSpace(stem)
                    ? PodcastFileNames.Name(style, entry.Title, entry.PublishedAt, extension)
                    : PodcastFileNames.Exact(stem, extension);
                if (takenStems is not null)
                {
                    fileName = PodcastFileNames.Distinct(fileName, takenStems, entry.PublishedAt);
                }

                var finalPath = Path.Combine(folder, fileName);
                var already = new FileInfo(finalPath);
                if (takenStems is null && already.Exists && already.Length >= PodcastFetcher.SmallestEpisodeBytes)
                {
                    _logger.LogDebug("Entry {Title} is already at {Path}", entry.Title, finalPath);
                    return new PodcastDownloadResult(finalPath, null, false);
                }

                partPath = Path.Combine(folder, PartName(fileName));
                long written;
                var source = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferBytes, useAsync: true);
                    await using (target.ConfigureAwait(false))
                    {
                        await source.CopyToAsync(target, BufferBytes, deadline.Token).ConfigureAwait(false);
                        written = target.Length;
                    }
                }

                var promised = response.Content.Headers.ContentLength;
                if (promised is > 0 && written != promised.Value)
                {
                    _logger.LogWarning("Entry {Title} arrived short: {Written} of {Promised} bytes from {Url}", entry.Title, written, promised.Value, uri);
                    File.Delete(partPath);
                    return Failed(FormattableString.Invariant($"Only {written} of {promised.Value} bytes arrived."), gone: false);
                }

                if (written < PodcastFetcher.SmallestEpisodeBytes)
                {
                    _logger.LogWarning("Entry {Title} arrived with only {Written} bytes from {Url}, too few to be an episode", entry.Title, written, uri);
                    File.Delete(partPath);
                    return Failed(FormattableString.Invariant($"Only {written} bytes arrived, too few to be an episode."), gone: false);
                }

                if (await LooksLikeMarkupAsync(partPath, deadline.Token).ConfigureAwait(false))
                {
                    _logger.LogWarning("Entry {Title} arrived as a web page rather than audio from {Url}", entry.Title, uri);
                    File.Delete(partPath);
                    return Failed("The audio address answered with a web page, not audio.", gone: false);
                }

                // Overwrite only what the checks above let through: an empty file or a saved error page.
                File.Move(partPath, finalPath, overwrite: true);
                partPath = null;
                TakeOwnershipFromFolder(finalPath, folder);
                _logger.LogInformation("Fetched {Title} to {Path} ({Bytes} bytes)", entry.Title, finalPath, written);
                return new PodcastDownloadResult(finalPath, null, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                DeleteQuietly(partPath);
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Entry {Title} could not be fetched from {Url}", entry.Title, uri);
                DeleteQuietly(partPath);
                return Failed(ex is OperationCanceledException ? "The download took too long." : ex.Message, gone: false);
            }
        }

        /// <summary>
        /// Whether a content type is one no episode is served as.
        /// </summary>
        /// <param name="contentType">The media type, without parameters, or null.</param>
        /// <returns>True for a page, a feed or an error document; false for audio or for no type at all.</returns>
        internal static bool IsNotAudio(string? contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType))
            {
                return false;
            }

            var bare = contentType.Trim();
            foreach (var type in _notAudioTypes)
            {
                if (type.EndsWith('/', StringComparison.Ordinal) ? bare.StartsWith(type, StringComparison.OrdinalIgnoreCase) : string.Equals(bare, type, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether a file starts the way a web page or an XML document does.
        /// </summary>
        /// <param name="bytes">The file's first bytes.</param>
        /// <returns>True when, after any byte-order mark and whitespace, the first character is a less-than sign.</returns>
        internal static bool LooksLikeMarkup(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                bytes = bytes[3..];
            }

            foreach (var b in bytes)
            {
                if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                {
                    continue;
                }

                return b == (byte)'<';
            }

            return false;
        }

        private static PodcastDownloadResult Failed(string error, bool gone)
        {
            return new PodcastDownloadResult(null, error, gone);
        }

        private static async Task<bool> LooksLikeMarkupAsync(string path, CancellationToken cancellationToken)
        {
            var head = new byte[SniffBytes];
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, SniffBytes, useAsync: true);
            await using (stream.ConfigureAwait(false))
            {
                var read = await stream.ReadAsync(head, cancellationToken).ConfigureAwait(false);
                return LooksLikeMarkup(head.AsSpan(0, read));
            }
        }

        /// <summary>
        /// The name a file has while it is still arriving.
        /// </summary>
        /// <param name="fileName">Its final name.</param>
        /// <returns>The name: dot-prefixed, so the library ignores it, and ".part" so a person can tell.</returns>
        internal static string PartName(string fileName)
        {
            return "." + fileName + ".part";
        }

        private static void DeleteQuietly(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // A part file left behind is overwritten by the next attempt.
            }
            catch (UnauthorizedAccessException)
            {
                // Likewise.
            }
        }

        private void TakeOwnershipFromFolder(string path, string folder)
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not set the mode of {Path}", path);
            }

            if (!OperatingSystem.IsLinux())
            {
                return;
            }

            try
            {
                var startInfo = new ProcessStartInfo("chown", new[] { "--reference=" + folder, path })
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                using var process = Process.Start(startInfo);
                if (process is null)
                {
                    return;
                }

                if (!process.WaitForExit((int)_chownTimeout.TotalMilliseconds))
                {
                    process.Kill();
                    _logger.LogDebug("chown of {Path} did not finish in time", path);
                }
                else if (process.ExitCode != 0)
                {
                    _logger.LogDebug("chown of {Path} said: {Error}", path, process.StandardError.ReadToEnd().Trim());
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                _logger.LogDebug(ex, "Could not give {Path} its folder's owner", path);
            }
        }
    }
}

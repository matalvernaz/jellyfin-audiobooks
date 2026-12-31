using System;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.Helpers.DirectHls;
using Jellyfin.Api.Models.StreamingDtos;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Streams an MP4-family audio file as HLS pieces cut straight from it.
/// </summary>
/// <remarks>
/// <para>
/// Apple's player cannot stream an MP4 whose index (its moov box) is too big for its read-ahead cache. Measured
/// on a Mac: a 31.8 MB index streams, a 37 MB one never becomes ready, and a 66 hour single-file book carries
/// 45 MB. The same file played from the phone's storage starts at once, so the audio is fine; only streaming it
/// as one file is not.
/// </para>
/// <para>
/// This serves such a file as an HLS playlist of 30 second pieces, each a small header built from the file's own
/// sample tables plus the file's own sample bytes. Nothing is decoded, converted or written to disk, there is no
/// transcoding job, and the playlist is the whole file from zero, so a player seeks in it itself. The 24 hour seek
/// fix shipped in the same build, so a client that finds this endpoint can also trust server-made streams past
/// 24 hours.
/// </para>
/// <para>
/// Its own controller for the reason <see cref="AudioBooksController"/> gives: a new file costs nothing to rebase.
/// </para>
/// </remarks>
[Authorize]
[Route("")]
[Tags("DirectHls")]
public class DirectHlsController : BaseJellyfinApiController
{
    private const string PlaylistContentType = "application/vnd.apple.mpegurl";
    private const string PieceContentType = "audio/mp4";

    private static readonly DirectHlsIndexCache _indexes = new(8);
    private static readonly string[] _mp4Containers = ["mov", "mp4", "m4a", "m4b"];

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ILogger<DirectHlsController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DirectHlsController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="mediaSourceManager">Instance of the <see cref="IMediaSourceManager"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{DirectHlsController}"/> interface.</param>
    public DirectHlsController(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IMediaSourceManager mediaSourceManager,
        ILogger<DirectHlsController> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _mediaSourceManager = mediaSourceManager;
        _logger = logger;
    }

    /// <summary>
    /// Gets whether an audio file can be streamed as direct HLS, and the size of its index.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="mediaSourceId">Optional. The media source; the item's first when unstated.</param>
    /// <response code="200">The answer, including a refusal and its reason.</response>
    /// <response code="404">Item or media source not found.</response>
    /// <returns>A <see cref="DirectHlsInfo"/>.</returns>
    [HttpGet("DirectHls/{itemId}/Info")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DirectHlsInfo>> GetDirectHlsInfo(
        [FromRoute, Required] Guid itemId,
        [FromQuery] string? mediaSourceId)
    {
        var source = FindSource(itemId, mediaSourceId);
        if (source.Missing)
        {
            return NotFound();
        }

        var info = new DirectHlsInfo { SegmentSeconds = Mp4AudioIndex.SegmentSeconds, Version = source.Version };
        if (source.Refusal is not null)
        {
            info.Reason = source.Refusal;
            return info;
        }

        var (index, refusal) = await GetIndexAsync(source.Path, source.Version).ConfigureAwait(false);
        if (index is null)
        {
            info.Reason = refusal;
            return info;
        }

        info.Supported = true;
        info.IndexBytes = index.IndexBytes;
        info.IndexAtStart = index.IndexAtStart;
        info.Codec = index.Codec;
        info.DurationTicks = (long)(index.TotalDuration * (ulong)TimeSpan.TicksPerSecond / index.TimeScale);
        info.SegmentCount = index.SegmentCount;
        return info;
    }

    /// <summary>
    /// Gets the direct HLS playlist of an audio file: the whole file from zero.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="mediaSourceId">Optional. The media source; the item's first when unstated.</param>
    /// <response code="200">Playlist returned.</response>
    /// <response code="404">Item or media source not found.</response>
    /// <response code="409">The file cannot be served this way; the reason is in the body.</response>
    /// <returns>A <see cref="FileContentResult"/> containing the playlist.</returns>
    /// <remarks>
    /// Every address in it repeats the request's ApiKey, the media source and the file's version, because a
    /// player fetching pieces has no other way to carry them.
    /// </remarks>
    [HttpGet("DirectHls/{itemId}/main.m3u8", Name = "GetDirectHlsPlaylist")]
    [HttpHead("DirectHls/{itemId}/main.m3u8", Name = "HeadDirectHlsPlaylist")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesPlaylistFile]
    public async Task<ActionResult> GetDirectHlsPlaylist(
        [FromRoute, Required] Guid itemId,
        [FromQuery] string? mediaSourceId)
    {
        var source = FindSource(itemId, mediaSourceId);
        if (source.Missing)
        {
            return NotFound();
        }

        if (source.Refusal is not null)
        {
            return Conflict(source.Refusal);
        }

        var (index, refusal) = await GetIndexAsync(source.Path, source.Version).ConfigureAwait(false);
        if (index is null)
        {
            return Conflict(refusal);
        }

        var playlist = Mp4PieceWriter.BuildPlaylist(index, PieceQuery(source));
        return File(Encoding.UTF8.GetBytes(playlist), PlaylistContentType);
    }

    /// <summary>
    /// Gets the direct HLS init segment of an audio file.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="mediaSourceId">Optional. The media source; the item's first when unstated.</param>
    /// <param name="v">Optional. The file version the playlist was made from.</param>
    /// <response code="200">Init segment returned.</response>
    /// <response code="404">Item or media source not found.</response>
    /// <response code="409">The file cannot be served this way.</response>
    /// <response code="410">The file has changed since the playlist was made; ask for the playlist again.</response>
    /// <returns>A <see cref="FileContentResult"/> containing the init segment.</returns>
    [HttpGet("DirectHls/{itemId}/init.mp4", Name = "GetDirectHlsInit")]
    [HttpHead("DirectHls/{itemId}/init.mp4", Name = "HeadDirectHlsInit")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    [ProducesAudioFile]
    public async Task<ActionResult> GetDirectHlsInit(
        [FromRoute, Required] Guid itemId,
        [FromQuery] string? mediaSourceId,
        [FromQuery] string? v)
    {
        var source = FindSource(itemId, mediaSourceId);
        if (source.Missing)
        {
            return NotFound();
        }

        if (source.Refusal is not null)
        {
            return Conflict(source.Refusal);
        }

        if (!string.IsNullOrEmpty(v) && !string.Equals(v, source.Version, StringComparison.Ordinal))
        {
            return StatusCode(StatusCodes.Status410Gone, "the file has changed; ask for the playlist again");
        }

        var (index, refusal) = await GetIndexAsync(source.Path, source.Version).ConfigureAwait(false);
        if (index is null)
        {
            return Conflict(refusal);
        }

        return File(Mp4PieceWriter.BuildInitSegment(index), PieceContentType, enableRangeProcessing: true);
    }

    /// <summary>
    /// Gets one direct HLS piece of an audio file.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="segment">The piece, counted from zero.</param>
    /// <param name="mediaSourceId">Optional. The media source; the item's first when unstated.</param>
    /// <param name="v">Optional. The file version the playlist was made from.</param>
    /// <response code="200">Piece returned.</response>
    /// <response code="404">Item, media source or piece not found.</response>
    /// <response code="409">The file cannot be served this way.</response>
    /// <response code="410">The file has changed since the playlist was made; ask for the playlist again.</response>
    /// <returns>A <see cref="FileContentResult"/> containing the piece.</returns>
    [HttpGet("DirectHls/{itemId}/{segment:int}.m4s", Name = "GetDirectHlsPiece")]
    [HttpHead("DirectHls/{itemId}/{segment:int}.m4s", Name = "HeadDirectHlsPiece")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    [ProducesAudioFile]
    public async Task<ActionResult> GetDirectHlsPiece(
        [FromRoute, Required] Guid itemId,
        [FromRoute, Required] int segment,
        [FromQuery] string? mediaSourceId,
        [FromQuery] string? v)
    {
        var source = FindSource(itemId, mediaSourceId);
        if (source.Missing)
        {
            return NotFound();
        }

        if (source.Refusal is not null)
        {
            return Conflict(source.Refusal);
        }

        if (!string.IsNullOrEmpty(v) && !string.Equals(v, source.Version, StringComparison.Ordinal))
        {
            return StatusCode(StatusCodes.Status410Gone, "the file has changed; ask for the playlist again");
        }

        var (index, refusal) = await GetIndexAsync(source.Path, source.Version).ConfigureAwait(false);
        if (index is null)
        {
            return Conflict(refusal);
        }

        if (segment < 0 || segment >= index.SegmentCount)
        {
            return NotFound();
        }

        var file = AsyncFile.OpenRead(source.Path);
        await using (file.ConfigureAwait(false))
        {
            var piece = await index.ReadPieceAsync(file, segment, HttpContext.RequestAborted).ConfigureAwait(false);
            return File(piece, PieceContentType, enableRangeProcessing: true);
        }
    }

    private static bool IsMp4Container(string? container)
        => !string.IsNullOrEmpty(container)
            && container.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Any(name => _mp4Containers.Contains(name, StringComparer.OrdinalIgnoreCase));

    private string PieceQuery(SourceLookup source)
    {
        var query = new StringBuilder("?v=");
        query.Append(Uri.EscapeDataString(source.Version));
        if (!string.IsNullOrEmpty(source.MediaSourceId))
        {
            query.Append("&mediaSourceId=").Append(Uri.EscapeDataString(source.MediaSourceId));
        }

        var apiKey = Request.Query["ApiKey"].ToString();
        if (!string.IsNullOrEmpty(apiKey))
        {
            query.Append("&ApiKey=").Append(Uri.EscapeDataString(apiKey));
        }

        return query.ToString();
    }

    private SourceLookup FindSource(Guid itemId, string? mediaSourceId)
    {
        var userId = RequestHelpers.GetUserId(User, null);
        var user = userId.IsEmpty() ? null : _userManager.GetUserById(userId);
        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        if (item is null)
        {
            return SourceLookup.NotFound;
        }

        if (item.MediaType != MediaType.Audio)
        {
            return SourceLookup.Refused("the item is not audio");
        }

        var sources = _mediaSourceManager.GetStaticMediaSources(item, false, user);
        var source = string.IsNullOrEmpty(mediaSourceId)
            ? sources.FirstOrDefault()
            : sources.FirstOrDefault(candidate => string.Equals(candidate.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return SourceLookup.NotFound;
        }

        if (source.Protocol != MediaProtocol.File || string.IsNullOrEmpty(source.Path))
        {
            return SourceLookup.Refused("the media source is not a file on this server");
        }

        if (!IsMp4Container(source.Container))
        {
            return SourceLookup.Refused("the file is not an MP4-family file");
        }

        var file = new FileInfo(source.Path);
        if (!file.Exists)
        {
            return SourceLookup.Refused("the file is missing");
        }

        var version = string.Create(CultureInfo.InvariantCulture, $"{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}");
        return new SourceLookup(false, null, source.Path, version, mediaSourceId);
    }

    private async Task<(Mp4AudioIndex? Index, string? Refusal)> GetIndexAsync(string path, string version)
    {
        var (task, started) = _indexes.Get(path, version);
        var began = Stopwatch.GetTimestamp();
        try
        {
            var index = await task.ConfigureAwait(false);
            if (started)
            {
                _logger.LogInformation(
                    "Direct HLS read the index of {Path}: {Samples} samples, {Pieces} pieces, index {IndexBytes} bytes, in {Elapsed} ms",
                    path,
                    index.SampleCount,
                    index.SegmentCount,
                    index.IndexBytes,
                    (long)Stopwatch.GetElapsedTime(began).TotalMilliseconds);
            }

            return (index, null);
        }
        catch (InvalidDataException ex)
        {
            if (started)
            {
                _logger.LogInformation("Direct HLS cannot serve {Path}: {Reason}", path, ex.Message);
            }

            return (null, ex.Message);
        }
        catch
        {
            // Not kept: a file that could not be read this time may be readable the next.
            _indexes.Forget(path, version);
            throw;
        }
    }

    private readonly record struct SourceLookup(bool Missing, string? Refusal, string Path, string Version, string? MediaSourceId)
    {
        public static SourceLookup NotFound => new(true, null, string.Empty, string.Empty, null);

        public static SourceLookup Refused(string reason) => new(false, reason, string.Empty, string.Empty, null);
    }
}

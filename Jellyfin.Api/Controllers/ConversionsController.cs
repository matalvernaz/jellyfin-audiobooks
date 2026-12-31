using System;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.Models.ConversionDtos;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Smaller copies of films and episodes for EchoFin's downloads: ask for one, see where it has got to, fetch it, let go.
/// </summary>
/// <remarks>
/// Every action is a signed-in user's own (an API key is nobody's and is refused), and every one but letting go checks
/// again, each time, that the user can see the item and may download it (EnableContentDownloading): 403 otherwise, as
/// /Items/{id}/Download answers. A copy the user does not hold is 404, whatever its id, so ids cannot be tried out.
/// </remarks>
[Route("EchoFin/Conversions")]
[Authorize]
[Tags("EchoFin")]
public class ConversionsController : BaseJellyfinApiController
{
    /// <summary>
    /// What a 404 says when it is the copies that are missing, not the copy: the app offers no smaller sizes on any 404 here.
    /// </summary>
    private const string NotOffered = "This server does not make smaller copies.";

    /// <summary>
    /// What a 403 says.
    /// </summary>
    private const string MayNotDownload = "This account cannot download this.";

    private readonly IConversions _conversions;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConversionsController"/> class.
    /// </summary>
    /// <param name="conversions">The smaller copies.</param>
    /// <param name="libraryManager">The library manager, for whether the user can see an item.</param>
    /// <param name="userManager">The user manager.</param>
    public ConversionsController(IConversions conversions, ILibraryManager libraryManager, IUserManager userManager)
    {
        _conversions = conversions;
        _libraryManager = libraryManager;
        _userManager = userManager;
    }

    /// <summary>
    /// Asks for a smaller copy of one version of a film or episode, or joins the one already made or being made.
    /// </summary>
    /// <param name="request">The item, the version (media source id), the profile (Smaller or Smallest), and optionally the asking device's push token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <response code="202">Accepted: the copy as it is now (Queued, Converting, Ready, or Failed with the reason, as when there is no room).</response>
    /// <response code="400">Something is missing, or the item is not a film or episode, or the version is not one of its files.</response>
    /// <response code="403">The caller is not a signed-in user, cannot see the item, or may not download.</response>
    /// <response code="404">This server does not make smaller copies.</response>
    /// <returns>The copy.</returns>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversionInfo>> RequestConversion([FromBody, Required] ConversionRequest request, CancellationToken cancellationToken)
    {
        var user = SignedInUser();
        if (user is null)
        {
            return Forbid();
        }

        if (_conversions.Profiles() is null)
        {
            return NotFound(NotOffered);
        }

        if (request?.ItemId is not { } itemId || itemId.IsEmpty() || string.IsNullOrWhiteSpace(request.MediaSourceId) || request.Profile is not { } profile || !Enum.IsDefined(profile))
        {
            return BadRequest("An item id, a media source id and a profile (Smaller or Smallest) are needed.");
        }

        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        if (item is null || !item.CanDownload(user))
        {
            return StatusCode(StatusCodes.Status403Forbidden, MayNotDownload);
        }

        if (item is not Video video)
        {
            return BadRequest("Only films and episodes have smaller copies; books and music download as they are.");
        }

        try
        {
            var conversion = await _conversions.RequestAsync(user, video, request.MediaSourceId, profile, request.PushToken, cancellationToken).ConfigureAwait(false);
            return StatusCode(StatusCodes.Status202Accepted, conversion);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ConversionReason.Of(ex));
        }
        catch (InvalidOperationException)
        {
            return NotFound(NotOffered);
        }
    }

    /// <summary>
    /// Gets a smaller copy the caller asked for: where it has got to, and once it is ready its size, entity tag and tracks.
    /// </summary>
    /// <param name="conversionId">The copy's id.</param>
    /// <response code="200">Where the copy has got to.</response>
    /// <response code="403">The caller is not a signed-in user, or can no longer see or download the item.</response>
    /// <response code="404">The caller holds no copy with that id (it may have gone: ask again).</response>
    /// <returns>The copy as the caller sees it.</returns>
    [HttpGet("{conversionId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<ConversionInfo> GetConversion([FromRoute, Required] Guid conversionId)
    {
        var user = SignedInUser();
        if (user is null)
        {
            return Forbid();
        }

        var conversion = _conversions.Get(user.Id, conversionId);
        if (conversion is null)
        {
            return NotFound();
        }

        if (!MayDownload(user, conversion.ItemId))
        {
            return StatusCode(StatusCodes.Status403Forbidden, MayNotDownload);
        }

        return conversion;
    }

    /// <summary>
    /// Gets the finished file of a smaller copy the caller asked for, with its length and strong entity tag; ranges are
    /// honoured, so a download can resume.
    /// </summary>
    /// <param name="conversionId">The copy's id.</param>
    /// <response code="200">The whole file.</response>
    /// <response code="206">The part of the file asked for.</response>
    /// <response code="403">The caller is not a signed-in user, or can no longer see or download the item.</response>
    /// <response code="404">The caller holds no copy with that id, or its file has gone.</response>
    /// <response code="409">The copy is not ready yet (or failed): nothing unfinished is ever served.</response>
    /// <response code="416">The range asked for is outside the file.</response>
    /// <returns>The file, or the part asked for.</returns>
    [HttpGet("{conversionId:guid}/File", Name = "GetConversionFile")]
    [HttpHead("{conversionId:guid}/File", Name = "HeadConversionFile")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status416RangeNotSatisfiable)]
    [ProducesFile("video/x-matroska")]
    public ActionResult GetConversionFile([FromRoute, Required] Guid conversionId)
    {
        var user = SignedInUser();
        if (user is null)
        {
            return Forbid();
        }

        var conversion = _conversions.Get(user.Id, conversionId);
        if (conversion is null)
        {
            return NotFound();
        }

        if (!MayDownload(user, conversion.ItemId))
        {
            return StatusCode(StatusCodes.Status403Forbidden, MayNotDownload);
        }

        if (conversion.State != ConversionState.Ready)
        {
            return Conflict("The smaller copy is not ready yet.");
        }

        var file = _conversions.GetFile(user.Id, conversionId);
        if (file is null)
        {
            return NotFound();
        }

        // The file and the hold on the copy are let go on every way out of here, a 404 or any exception opening a file on
        // the network share, until the answer's stream owns them. A hold kept by mistake would keep the copy from ever
        // being taken for room or let go until the server restarted.
        FileStream? stream = null;
        var handedOver = false;
        try
        {
            FileStream opened;
            try
            {
                opened = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, IODefaults.FileStreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return NotFound();
            }

            stream = opened;
            if (opened.Length != file.Length)
            {
                // Never the file the entity tag was given for: nothing is served rather than the wrong bytes under that tag.
                return NotFound();
            }

            // A fetch that reached the end starts the copy's keeping time. Told after the answer is complete, so a dropped
            // connection is never taken for a phone that has it.
            var delivery = new DeliveryTrackingStream(opened, file.Lease);
            var userId = user.Id;
            var aborted = HttpContext.RequestAborted;
            HttpContext.Response.OnCompleted(() =>
            {
                if (delivery.ReachedEnd && !aborted.IsCancellationRequested)
                {
                    _conversions.MarkFetched(userId, conversionId);
                }

                return Task.CompletedTask;
            });

            var answer = new FileStreamResult(delivery, "video/x-matroska")
            {
                EntityTag = EntityTagHeaderValue.Parse(file.ETag),
                LastModified = new DateTimeOffset(DateTime.SpecifyKind(file.FinishedAt, DateTimeKind.Utc)),
                EnableRangeProcessing = true,
                FileDownloadName = file.FileName,
            };
            handedOver = true;
            return answer;
        }
        finally
        {
            if (!handedOver)
            {
                stream?.Dispose();
                file.Lease?.Dispose();
            }
        }
    }

    /// <summary>
    /// Lets go of the caller's hold on a smaller copy: their phone has it, or no longer wants it. A copy somebody else
    /// still holds stays for them; one nobody holds goes.
    /// </summary>
    /// <param name="conversionId">The copy.</param>
    /// <response code="204">Let go.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">The caller holds no copy with that id.</response>
    /// <returns>No content.</returns>
    [HttpDelete("{conversionId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult ReleaseConversion([FromRoute, Required] Guid conversionId)
    {
        var user = SignedInUser();
        if (user is null)
        {
            return Forbid();
        }

        return _conversions.Release(user.Id, conversionId) ? NoContent() : NotFound();
    }

    private User? SignedInUser()
    {
        var userId = User.GetUserId();
        return userId.IsEmpty() ? null : _userManager.GetUserById(userId);
    }

    private bool MayDownload(User user, Guid itemId)
    {
        var item = _libraryManager.GetItemById<BaseItem>(itemId, user);
        return item is not null && item.CanDownload(user);
    }
}

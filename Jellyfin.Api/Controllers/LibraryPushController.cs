using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Models.PodcastDtos;
using Jellyfin.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Model.LibraryNotices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Library notices, beside the podcast ones: a signed-in user's own switches, and the describing service's report that
/// audio description was added.
/// </summary>
/// <remarks>
/// A user's switches need a signed-in user; an API key is nobody's and is refused there. The report is an
/// administrator's, which a service on this server makes with its API key. Every route answers 404 where the server
/// does not send library notices (no notification key, or their mode is Off), so the app shows no switch that would
/// never ring.
/// </remarks>
[Route("Podcasts")]
[Authorize]
[Tags("Podcasts")]
[PodcastPushUnavailable]
public class LibraryPushController : BaseJellyfinApiController
{
    /// <summary>
    /// What a 404 says when it is the library notices that are missing.
    /// </summary>
    private const string NotOffered = "This server does not send library notices.";

    private readonly ILibraryNotices _notices;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryPushController"/> class.
    /// </summary>
    /// <param name="notices">The library notices.</param>
    public LibraryPushController(ILibraryNotices notices)
    {
        _notices = notices;
    }

    /// <summary>
    /// The caller's library switches: new episodes of shows they are watching (together, or each on its own), new films,
    /// new TV shows, new audiobooks, and audio description added. Each is off until turned on. ShowHoldHours is the
    /// server's: how long a show's next episodes wait after a notice, for those who have them together.
    /// </summary>
    /// <response code="200">The switches.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">This server does not send library notices.</response>
    /// <response code="503">The switches cannot be read just now; try again later.</response>
    /// <returns>The caller's switches.</returns>
    [HttpGet("Push/Library")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public ActionResult<LibraryPushSwitches> GetLibraryPush()
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        if (!_notices.IsOffered)
        {
            return NotFound(NotOffered);
        }

        return _notices.SwitchesOf(userId);
    }

    /// <summary>
    /// Changes some of the caller's library switches: each one named is set, each one left out keeps its value.
    /// </summary>
    /// <param name="change">The switches to change, e.g. {"Films": true}.</param>
    /// <response code="204">Changed.</response>
    /// <response code="400">The change names no switch.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">This server does not send library notices.</response>
    /// <response code="503">The switches cannot be read or saved just now; nothing changed, try again later.</response>
    /// <returns>No content.</returns>
    [HttpPost("Push/Library")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public ActionResult SetLibraryPush([FromBody, Required] LibraryPushSwitchesUpdate change)
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        if (!_notices.IsOffered)
        {
            return NotFound(NotOffered);
        }

        if (change is null || !(change.Episodes.HasValue || change.EachEpisode.HasValue || change.Films.HasValue || change.Shows.HasValue || change.Books.HasValue || change.Described.HasValue))
        {
            return BadRequest("Name at least one switch to change: Episodes, EachEpisode, Films, Shows, Books or Described.");
        }

        _notices.SetSwitches(userId, change);
        return NoContent();
    }

    /// <summary>
    /// Tells everyone who asked about audio description, and can see at least one of the items, that it was added.
    /// </summary>
    /// <remarks>
    /// For the describing service (describarr), calling with its API key once a show's descriptions are done. It names
    /// the items by id, or by the path of their file (which is all it knows of them), or both. Its sentence is the
    /// notification's text; a tap opens the newest of the items the person can see.
    /// </remarks>
    /// <param name="request">The items now described, and the sentence to tell.</param>
    /// <response code="200">Done; the body counts the users told and what was sent, failed and dropped.</response>
    /// <response code="400">No items, too many, none of them in the library, or no sentence; the body says which.</response>
    /// <response code="403">The caller is neither an administrator nor an API key.</response>
    /// <response code="404">This server does not send library notices.</response>
    /// <returns>The counts.</returns>
    [HttpPost("Push/Described")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LibraryNoticeResult>> AnnounceDescribed([FromBody, Required] DescribedNoticeRequest request)
    {
        if (!_notices.IsOffered)
        {
            return NotFound(NotOffered);
        }

        LibraryNoticeResult? result;
        try
        {
            result = await _notices.AnnounceDescribedAsync(
                request?.ItemIds ?? Array.Empty<Guid>(),
                request?.Paths ?? Array.Empty<string>(),
                request?.Summary ?? string.Empty,
                HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        if (result is null)
        {
            return BadRequest("None of those items is in the library.");
        }

        return result;
    }
}

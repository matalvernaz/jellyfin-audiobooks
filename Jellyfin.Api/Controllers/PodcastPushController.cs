using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Models.PodcastDtos;
using Jellyfin.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// New-episode notifications: a listener's devices, which shows each listener is told about, and a test for an administrator.
/// </summary>
/// <remarks>
/// Every action about a listener's own devices and shows needs a signed-in
/// user; an API key is nobody's and is refused there. The test is an
/// administrator's, and so is putting a notice on a user's devices, which a
/// service on this server does with its API key. A listener is told about,
/// and can ask about, only shows they can see.
/// </remarks>
[Route("Podcasts")]
[Authorize]
[Tags("Podcasts")]
[PodcastPushUnavailable]
public class PodcastPushController : BaseJellyfinApiController
{
    /// <summary>
    /// What a 404 says when it is the notifications that are missing, not the show: the app hides its switch on any 404.
    /// </summary>
    private const string NotSetUp = "This server does not send new-episode notifications.";

    /// <summary>
    /// What a 404 says to a service when the server cannot put notices on phones at all.
    /// </summary>
    private const string NotSending = "This server does not send notifications.";

    private readonly IPodcastPush _push;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="PodcastPushController"/> class.
    /// </summary>
    /// <param name="push">The notifications.</param>
    /// <param name="libraryManager">The library manager, for whether the caller can see a podcast.</param>
    /// <param name="userManager">The user manager.</param>
    public PodcastPushController(IPodcastPush push, ILibraryManager libraryManager, IUserManager userManager)
    {
        _push = push;
        _libraryManager = libraryManager;
        _userManager = userManager;
    }

    /// <summary>
    /// Registers the caller's device for new-episode notifications, or refreshes it. A token another user held moves to the caller.
    /// </summary>
    /// <param name="request">The device's push token, its environment ("production" or "sandbox") and its name.</param>
    /// <response code="204">Registered.</response>
    /// <response code="400">The token is not hexadecimal of a usable length, or the environment is neither.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">This server does not send notifications (its key is not set up or could not be read).</response>
    /// <returns>No content.</returns>
    [HttpPost("Push/Devices")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult RegisterPushDevice([FromBody, Required] PodcastPushDeviceRequest request)
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        if (!_push.IsAvailable)
        {
            return NotFound(NotSetUp);
        }

        try
        {
            _push.RegisterDevice(userId, request?.Token ?? string.Empty, request?.Environment ?? string.Empty, request?.DeviceName);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        return NoContent();
    }

    /// <summary>
    /// Forgets the caller's device (they signed out on it). A token the caller does not hold, or no device holds, is left alone.
    /// </summary>
    /// <remarks>
    /// The token travels in the body, never in the address: an address is written to access logs, and a push token
    /// is a way to reach the phone (review 2026-10-29).
    /// </remarks>
    /// <param name="request">The device's push token; the rest is not read.</param>
    /// <response code="204">Forgotten, or nothing to forget.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <returns>No content.</returns>
    [HttpPost("Push/Devices/Remove")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult RemovePushDevice([FromBody, Required] PodcastPushDeviceRequest request)
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        _push.RemoveDevice(userId, request?.Token ?? string.Empty);
        return NoContent();
    }

    /// <summary>
    /// The shows the caller is told about, by name: every one they asked about and can still see, sorted by name.
    /// </summary>
    /// <remarks>
    /// For the app's list of notification switches, which would otherwise have to ask about every show one at a time
    /// (2026-10-31). A show the caller can no longer see, or one gone from the library before the store was tidied, is
    /// left out.
    /// </remarks>
    /// <response code="200">The shows, each with its id and name.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">This server does not send notifications.</response>
    /// <returns>The shows the caller is told about.</returns>
    [HttpGet("Push/Shows")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PodcastNotifiedShows> GetPodcastPushShows()
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        if (!_push.IsAvailable)
        {
            return NotFound(NotSetUp);
        }

        var shows = new List<PodcastNotifiedShow>();
        foreach (var podcastId in _push.ShowsOf(userId))
        {
            // The store keeps a show until it is removed or tidied away, whoever can see it now.
            var podcast = VisiblePodcast(userId, podcastId);
            if (podcast is not null)
            {
                shows.Add(new PodcastNotifiedShow { Id = podcast.Id, Name = podcast.Name });
            }
        }

        var sorted = shows.OrderBy(show => show.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new PodcastNotifiedShows { Shows = sorted };
    }

    /// <summary>
    /// Whether the caller is told about a show's new episodes.
    /// </summary>
    /// <param name="podcastId">The podcast's item id.</param>
    /// <response code="200">The caller's choice.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">No podcast the caller can see has that id, or this server does not send notifications.</response>
    /// <returns>The choice.</returns>
    [HttpGet("{podcastId:guid}/Push")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PodcastPushNotify> GetPodcastPush([FromRoute, Required] Guid podcastId)
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        if (!_push.IsAvailable)
        {
            return NotFound(NotSetUp);
        }

        if (VisiblePodcast(userId, podcastId) is null)
        {
            return NotFound();
        }

        return new PodcastPushNotify { Notify = _push.IsNotifying(userId, podcastId) };
    }

    /// <summary>
    /// Sets whether the caller is told about a show's new episodes.
    /// </summary>
    /// <param name="podcastId">The podcast's item id.</param>
    /// <param name="request">The choice.</param>
    /// <response code="204">Set.</response>
    /// <response code="403">The caller is not a signed-in user.</response>
    /// <response code="404">No podcast the caller can see has that id, or this server does not send notifications.</response>
    /// <returns>No content.</returns>
    [HttpPost("{podcastId:guid}/Push")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult SetPodcastPush([FromRoute, Required] Guid podcastId, [FromBody, Required] PodcastPushNotify request)
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        if (!_push.IsAvailable)
        {
            return NotFound(NotSetUp);
        }

        if (VisiblePodcast(userId, podcastId) is null)
        {
            return NotFound();
        }

        _push.SetNotifying(userId, podcastId, request?.Notify ?? false);
        return NoContent();
    }

    /// <summary>
    /// Sends one test notification to each of the caller's own devices.
    /// </summary>
    /// <response code="200">Tried; the body counts what was sent, what failed and the devices dropped.</response>
    /// <response code="403">The caller is not a signed-in administrator.</response>
    /// <returns>The counts.</returns>
    [HttpPost("Push/Test")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PodcastPushTestResult>> SendTestPush()
    {
        var userId = User.GetUserId();
        if (userId.IsEmpty())
        {
            return Forbid();
        }

        return await _push.SendTestAsync(userId, HttpContext.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// Puts one notice on each of a user's devices, in the words of another service on this server.
    /// </summary>
    /// <remarks>
    /// For a companion such as Nextup, calling with its API key, to tell somebody what became of something they asked
    /// it for. The service decides who wants to hear what; this only delivers. A disabled account is told nothing.
    /// </remarks>
    /// <param name="userId">The user to tell.</param>
    /// <param name="notice">The title, text, kind, and what else the app is told.</param>
    /// <response code="200">Tried; the body counts what was sent, what failed and the devices dropped.</response>
    /// <response code="400">The notice is not one the server sends; the body says why.</response>
    /// <response code="403">The caller is neither an administrator nor an API key.</response>
    /// <response code="404">There is no such user, or this server does not send notifications.</response>
    /// <returns>The counts.</returns>
    [HttpPost("Push/Users/{userId:guid}/Notify")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PushNoticeResult>> NotifyUser([FromRoute, Required] Guid userId, [FromBody, Required] PushNotice notice)
    {
        if (!_push.IsAvailable)
        {
            return NotFound(NotSending);
        }

        PushNoticeResult? result;
        try
        {
            result = await _push.NotifyUserAsync(userId, notice, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        if (result is null)
        {
            return NotFound("No such user.");
        }

        return result;
    }

    private Podcast? VisiblePodcast(Guid userId, Guid podcastId)
    {
        var user = _userManager.GetUserById(userId);
        return user is null ? null : _libraryManager.GetItemById<Podcast>(podcastId, user);
    }
}

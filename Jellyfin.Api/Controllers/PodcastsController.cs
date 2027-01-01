using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Models.PodcastDtos;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Podcasts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Podcast subscriptions: placing an order for a feed, changing it, and seeing how far it has got.
/// </summary>
/// <remarks>
/// Ordering, organizing and changing an order are an administrator's. The list of
/// a podcast's feed entries, an entry's notes, and asking for particular entries
/// are anybody's who can see the podcast (2026-10-09): a listener's app shows the
/// episodes not downloaded beside those that are, and gets one when it is played.
/// A listener's request names at most <see cref="MostEntriesAListenerAsksFor"/>
/// entries and leaves where they go to the podcast's routes.
/// </remarks>
[Route("Podcasts")]
[Authorize]
[Tags("Podcasts")]
public class PodcastsController : BaseJellyfinApiController
{
    /// <summary>
    /// The most entries one request from a listener who is not an administrator may name.
    /// </summary>
    public const int MostEntriesAListenerAsksFor = 10;

    /// <summary>
    /// The most bytes an import request may carry: the longest file the parser takes (2,097,152
    /// characters) as a JSON string at up to six bytes a character, which is what a \uXXXX escape
    /// costs, plus the rest of the body. Below this a file too large is told so in a sentence,
    /// rather than cut off with a bare 413.
    /// </summary>
    public const int MostImportBytes = 13 * 1024 * 1024;

    private const string ListenersChooseNothing = "Choosing how much of a show to download, or how it is sorted into folders, is for a keyholder. Leave them out, and a show starts with its latest episode, or a serial show with its first.";
    private const string NotYourShow = "Only a keyholder or the person who added this show may do that.";
    private const string OnlyFollowingIsYours = "The person who added a show may start or stop following it, and choose whether its trailers and announcements are kept out; everything else about it is for a keyholder.";
    private const string PlayingNow = "Someone is listening to this show right now. Try again when they have stopped.";

    private readonly ILibraryManager _libraryManager;
    private readonly IPodcastFetcher _fetcher;
    private readonly IUserManager _userManager;
    private readonly ISessionManager _sessionManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="PodcastsController"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fetcher">The podcast fetcher.</param>
    /// <param name="userManager">The user manager, for whether the caller can see a podcast.</param>
    /// <param name="sessionManager">The session manager, for whether anyone is playing a show about to be removed.</param>
    public PodcastsController(ILibraryManager libraryManager, IPodcastFetcher fetcher, IUserManager userManager, ISessionManager sessionManager)
    {
        _libraryManager = libraryManager;
        _fetcher = fetcher;
        _userManager = userManager;
        _sessionManager = sessionManager;
    }

    /// <summary>
    /// Adds a show, for anyone signed in, the same way for everyone: the podcast's folder and item are created if the
    /// library lacks them, a new show is sorted into folders, and fetching starts with its first download (the latest
    /// episode, or a serial show's first), unless a keyholder chose otherwise. Whoever adds it chooses whether its
    /// trailers and announcements are kept out. A show already here is left as it is, unless a keyholder adds it again.
    /// </summary>
    /// <param name="request">The order. Anyone may say whether trailers are kept out; only a keyholder may say what to fetch first or how to sort it.</param>
    /// <response code="200">Added, or already here; the body is the podcast's standing and progress (for a listener, without its feed address, feeds, routes or errors).</response>
    /// <response code="400">The address is not a podcast feed, a listener's show would move into a folder already here, or there is no podcasts library.</response>
    /// <response code="403">A listener said what to fetch first or how to sort it.</response>
    /// <returns>The podcast's standing and progress.</returns>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PodcastFetchStatus>> SubscribeToPodcast([FromBody, Required] PodcastSubscribeRequest request)
    {
        var keyholder = User.IsInRole(UserRoles.Administrator);
        if (!keyholder && (request.Backfill is not null || request.Organize is not null))
        {
            return StatusCode(StatusCodes.Status403Forbidden, ListenersChooseNothing);
        }

        try
        {
            // Sorted unless a keyholder says otherwise: everyone's add from the app is
            // the same add.
            var status = await _fetcher.SubscribeAsync(request.FeedUrl, request.Title, request.Backfill, keyholder ? request.Organize ?? true : true, request.SkipTrailers ?? true, Caller(), keyholder, HttpContext.RequestAborted).ConfigureAwait(false);
            return keyholder ? status : ForListener(status);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// Imports the shows an OPML file lists: every feed in it that is not here yet is ordered, one at a time in the background.
    /// </summary>
    /// <param name="request">The file's text and the order each new show gets.</param>
    /// <response code="202">The import has started; the body says how far it has got and carries its id.</response>
    /// <response code="400">The text is not an OPML file with feeds in it, is too large, or the backfill is not a choice.</response>
    /// <response code="409">An import is already being read.</response>
    /// <returns>Accepted, with the import as it starts.</returns>
    [HttpPost("Import")]
    [RequestSizeLimit(MostImportBytes)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<PodcastImportStatus> ImportPodcasts([FromBody, Required] PodcastImportRequest request)
    {
        var keyholder = User.IsInRole(UserRoles.Administrator);
        if (!keyholder && (request.Backfill is not null || request.Organize is not null))
        {
            return StatusCode(StatusCodes.Status403Forbidden, ListenersChooseNothing);
        }

        try
        {
            return Accepted(_fetcher.StartImport(request.Opml ?? string.Empty, request.Backfill, request.Organize ?? true, request.SkipTrailers ?? true, Caller(), keyholder));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    /// <summary>
    /// How far an import has got.
    /// </summary>
    /// <param name="importId">The import's id, from the answer that started it.</param>
    /// <response code="200">The import, with what became of each feed so far.</response>
    /// <response code="404">The server no longer has an import with that id; importing the file again is safe, since shows already here are left as they are.</response>
    /// <returns>The import.</returns>
    [HttpGet("Import/{importId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PodcastImportStatus> GetPodcastImport([FromRoute, Required] string importId)
    {
        var status = _fetcher.ImportStatus(importId, Caller(), User.IsInRole(UserRoles.Administrator));
        if (status is null)
        {
            return NotFound();
        }

        return status;
    }

    /// <summary>
    /// Searches Apple's podcast directory by name, for anyone looking for a show to add.
    /// </summary>
    /// <param name="term">What to look for.</param>
    /// <response code="200">The shows found, each marked when it is already here; empty when nothing was found or the directory did not answer.</response>
    /// <returns>The shows.</returns>
    [HttpGet("Search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PodcastSearchResult>>> SearchPodcasts([FromQuery, Required] string term)
    {
        return Ok(await _fetcher.SearchAsync(term, HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>
    /// What a feed is, read before anyone adds it: the show, how many episodes it has, its newest, and what adding it
    /// would download first (the latest episode, or a serial show's first).
    /// </summary>
    /// <remarks>
    /// A POST with the address in the body, though it changes nothing: a donor feed's address is a password, and a
    /// query string is written to the proxy's access log. What it says is downloaded first is what the add would
    /// download: sorted into folders, as everyone's add from the app is, with the show's trailers and announcements kept
    /// out or let in as the request says.
    /// </remarks>
    /// <param name="request">The feed's address, and whether the add keeps trailers out.</param>
    /// <response code="200">Read.</response>
    /// <response code="400">The address is not a web address, is plainly a mistake, or the feed could not be read.</response>
    /// <returns>The preview.</returns>
    [HttpPost("Preview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PodcastPreview>> PreviewPodcastFeed([FromBody, Required] PodcastPreviewRequest request)
    {
        try
        {
            var preview = await _fetcher.PreviewFeedAsync(request.FeedUrl, request.SkipTrailers ?? true, HttpContext.RequestAborted).ConfigureAwait(false);
            return preview is null ? BadRequest("The feed could not be read.") : preview;
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// A podcast's standing order and how far its folder has got.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <response code="200">Found; the body is the podcast's standing and progress.</response>
    /// <response code="404">No podcast has that id.</response>
    /// <returns>The status.</returns>
    [HttpGet("{itemId}/Subscription")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PodcastFetchStatus>> GetPodcastSubscription([FromRoute, Required] Guid itemId)
    {
        var podcast = _libraryManager.GetItemById<Podcast>(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        return await _fetcher.StatusAsync(podcast, HttpContext.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// Changes a podcast's standing order. A keyholder may change any of it; the person who added the show may only
    /// start or stop following it, and choose whether its trailers and announcements are kept out.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <param name="update">The change.</param>
    /// <response code="200">Changed; the body is the podcast's standing afterwards (for a listener, without its feed address, feeds, routes or errors).</response>
    /// <response code="400">The back catalogue choice, the number to keep or a route could not be read.</response>
    /// <response code="403">Not a keyholder, and either not the person who added the show or changing more than whether it is followed and whether its trailers are kept out.</response>
    /// <response code="404">No podcast the caller can see has that id.</response>
    /// <returns>The status after the change.</returns>
    [HttpPost("{itemId}/Subscription")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PodcastFetchStatus>> SetPodcastSubscription([FromRoute, Required] Guid itemId, [FromBody, Required] PodcastSubscriptionUpdate update)
    {
        var keyholder = User.IsInRole(UserRoles.Administrator);
        var podcast = keyholder ? _libraryManager.GetItemById<Podcast>(itemId) : VisiblePodcast(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        if (!keyholder)
        {
            // The person who added a show may start or stop following it, and keep its
            // trailers out or let them in, and nothing else.
            if ((update.Subscribed is null && update.SkipTrailers is null) || update.Backfill is not null || update.Keep is not null || update.Routes is not null || update.Feeds is not null || update.HeldBy is not null)
            {
                return StatusCode(StatusCodes.Status403Forbidden, OnlyFollowingIsYours);
            }

            if (!_fetcher.Standing(podcast, User.GetUserId(), false).CanChangeFollowing)
            {
                return StatusCode(StatusCodes.Status403Forbidden, NotYourShow);
            }

            var changed = await _fetcher.SetSubscriptionAsync(podcast, update.Subscribed, null, null, null, null, null, update.SkipTrailers, HttpContext.RequestAborted).ConfigureAwait(false);
            return ForListener(changed);
        }

        try
        {
            return await _fetcher.SetSubscriptionAsync(podcast, update.Subscribed, update.Backfill, update.Keep, update.Routes, update.Feeds, update.HeldBy, update.SkipTrailers, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// A show's standing as the caller may know it: whether it is followed, and whether they may change that or remove it.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <response code="200">The standing; it carries no feed address.</response>
    /// <response code="404">No podcast the caller can see has that id.</response>
    /// <returns>The standing.</returns>
    [HttpGet("{itemId}/Standing")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<PodcastStanding> GetPodcastStanding([FromRoute, Required] Guid itemId)
    {
        var podcast = VisiblePodcast(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        return _fetcher.Standing(podcast, User.GetUserId(), User.IsInRole(UserRoles.Administrator));
    }

    /// <summary>
    /// Removes a show: its order, its library item and its folder. For a keyholder, or the person who added it.
    /// </summary>
    /// <remarks>
    /// Nothing is removed while anyone is playing one of its episodes (an open file on the network share makes a
    /// folder's removal stop halfway), while it is still downloading after a short wait, when its folder is not inside
    /// the podcasts library, or when the folder holds audio the server did not fetch for it: files filed by hand are
    /// somebody's work, and stay.
    /// </remarks>
    /// <param name="itemId">The podcast's item id.</param>
    /// <response code="204">Removed.</response>
    /// <response code="403">Only a keyholder or the person who added it may remove it.</response>
    /// <response code="404">No podcast the caller can see has that id.</response>
    /// <response code="409">Someone is playing it, it is downloading, or its folder is not the server's to remove; the body says which.</response>
    /// <returns>Nothing, or why not.</returns>
    [HttpDelete("{itemId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> RemovePodcast([FromRoute, Required] Guid itemId)
    {
        var keyholder = User.IsInRole(UserRoles.Administrator);
        var podcast = keyholder ? _libraryManager.GetItemById<Podcast>(itemId) : VisiblePodcast(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        var userId = User.GetUserId();
        if (!_fetcher.Standing(podcast, userId, keyholder).CanRemove)
        {
            return StatusCode(StatusCodes.Status403Forbidden, NotYourShow);
        }

        if (SomeoneIsPlaying(podcast))
        {
            return Conflict(PlayingNow);
        }

        // Asked again once any fetch of the show has finished: somebody may start
        // listening while the removal waits for it.
        try
        {
            return await _fetcher.RemoveAsync(podcast, userId, keyholder, () => SomeoneIsPlaying(podcast), HttpContext.RequestAborted).ConfigureAwait(false) switch
            {
                PodcastRemovalOutcome.Removed => NoContent(),
                PodcastRemovalOutcome.NotYours => StatusCode(StatusCodes.Status403Forbidden, NotYourShow),
                PodcastRemovalOutcome.SomeoneIsPlaying => Conflict(PlayingNow),
                PodcastRemovalOutcome.StillFetching => Conflict("This show is downloading right now. Try again once its download has finished."),
                PodcastRemovalOutcome.OutsideTheLibrary => Conflict("This show's folder is not inside the podcasts library, so nothing was removed."),
                _ => Conflict("This show's folder holds audio the server did not download for it, so nothing was removed. A keyholder can sort those files out by hand."),
            };
        }
        catch (IOException)
        {
            return Conflict("Some of the show's files could not be removed just now. Try again in a minute.");
        }
        catch (UnauthorizedAccessException)
        {
            return Conflict("The server is not allowed to remove some of this show's files, so the show was not removed. A keyholder can sort out its folder by hand.");
        }
    }

    /// <summary>
    /// Changes who a show counts as added by. That person may then stop following it and remove it, as a keyholder may,
    /// and whoever it counted as added by before no longer may. For a keyholder; it takes effect at once.
    /// </summary>
    /// <remarks>
    /// It waits its turn with a removal or a fetch of the same show, briefly, so a show is never handed over while it is
    /// being removed. A show with no order on the server is refused rather than given one.
    /// </remarks>
    /// <param name="itemId">The podcast's item id.</param>
    /// <param name="update">The account the show is to count as added by, or none.</param>
    /// <response code="204">Changed.</response>
    /// <response code="400">No account has that id, or that account is disabled.</response>
    /// <response code="404">No podcast has that id, or it has no order on the server to hand over.</response>
    /// <response code="409">The show is downloading right now, so nothing changed.</response>
    /// <returns>Nothing, or why not.</returns>
    [HttpPost("{itemId}/AddedBy")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> SetPodcastAddedBy([FromRoute, Required] Guid itemId, [FromBody, Required] PodcastAddedByUpdate update)
    {
        var podcast = _libraryManager.GetItemById<Podcast>(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        if (update.UserId is { } userId)
        {
            // The user manager refuses an empty id outright, so it is turned away here.
            var account = userId.IsEmpty() ? null : _userManager.GetUserById(userId);
            if (account is null)
            {
                return BadRequest("No account on this server has that id.");
            }

            if (account.HasPermission(PermissionKind.IsDisabled))
            {
                return BadRequest("That account is disabled, so it cannot be given a show.");
            }
        }

        return await _fetcher.SetAddedByAsync(podcast, update.UserId, HttpContext.RequestAborted).ConfigureAwait(false) switch
        {
            PodcastHandOverOutcome.Changed => NoContent(),
            PodcastHandOverOutcome.StillFetching => Conflict("This show is downloading right now. Try again once its download has finished."),
            PodcastHandOverOutcome.NoOrder => NotFound("This show has no order on the server, so there is nothing to hand over."),
            _ => NotFound(),
        };
    }

    /// <summary>
    /// What the next fetch of a podcast would download and where each file would go, worked out the way the fetch works it out, without downloading anything.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <param name="followed">Work it out as if the podcast were followed, or not; leave out for as it is. "true" on a paused podcast shows what resuming it would bring.</param>
    /// <response code="200">Worked out; the body lists each entry the next fetch would download.</response>
    /// <response code="404">No podcast has that id.</response>
    /// <returns>The preview.</returns>
    [HttpGet("{itemId}/Plan")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PodcastFetchPreview>> GetPodcastFetchPlan([FromRoute, Required] Guid itemId, [FromQuery] bool? followed)
    {
        var podcast = _libraryManager.GetItemById<Podcast>(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        return await _fetcher.PreviewAsync(podcast, followed, HttpContext.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// Every entry the podcast's feeds list, newest first, with whether it is here already, kept out by a rule, or coming with the next fetch. An entry not here can be asked for by its id. Anyone but a keyholder is not given an entry a rule keeps out that is not here.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <param name="held">Optional. True for the entries the library holds only, false for those it does not.</param>
    /// <param name="folderId">Optional. Only entries that would be filed in this folder of the podcast's; the podcast's own id for its own folder.</param>
    /// <param name="excluded">Optional. False to leave out the entries a rule keeps out.</param>
    /// <response code="200">The entries; empty when no feed could be read, or the folder is not one of the podcast's.</response>
    /// <response code="404">No podcast the caller can see has that id.</response>
    /// <returns>The entries.</returns>
    [HttpGet("{itemId}/Entries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<PodcastFeedEntrySummary>>> GetPodcastEntries(
        [FromRoute, Required] Guid itemId,
        [FromQuery] bool? held,
        [FromQuery] Guid? folderId,
        [FromQuery] bool? excluded)
    {
        var podcast = VisiblePodcast(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        string? folder = null;
        if (folderId is { } id)
        {
            folder = FolderWithin(podcast, id);
            if (folder is null)
            {
                return Ok<IReadOnlyList<PodcastFeedEntrySummary>>(Array.Empty<PodcastFeedEntrySummary>());
            }
        }

        return Ok(await _fetcher.EntriesAsync(podcast, User.GetUserId(), held, folder, excluded, User.IsInRole(UserRoles.Administrator), HttpContext.RequestAborted).ConfigureAwait(false));
    }

    /// <summary>
    /// One feed entry's show notes, in the Markdown the fetcher writes to an episode.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <param name="id">The entry's id, as the entries list gives it.</param>
    /// <response code="200">The entry's id and notes.</response>
    /// <response code="404">No podcast the caller can see has that id, or none of its feeds lists the entry.</response>
    /// <returns>The notes.</returns>
    [HttpGet("{itemId}/Entries/Notes")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PodcastEntryNotes>> GetPodcastEntryNotes([FromRoute, Required] Guid itemId, [FromQuery, Required] string id)
    {
        var podcast = VisiblePodcast(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        var notes = await _fetcher.NotesAsync(podcast, id, HttpContext.RequestAborted).ConfigureAwait(false);
        return notes is null ? NotFound() : notes;
    }

    /// <summary>
    /// Fetches particular entries now, in the background, each filed by the podcast's routes or, for an administrator, where the request says; and, for an administrator asking for none, the podcast's due episodes, including any given up on after repeated failures.
    /// </summary>
    /// <param name="itemId">The podcast's item id.</param>
    /// <param name="request">Entries to fetch whatever the podcast's order says. A listener who is not an administrator must name 1 to 10, without folders or names.</param>
    /// <response code="202">The fetch was started. Asking for particular entries answers with the podcast's status, for a listener without its feeds, routes and errors.</response>
    /// <response code="400">An entry is in none of the podcast's feeds or is here already, its folder or name cannot be used, or a listener's request names too many entries, a folder or name, or an entry a rule keeps out.</response>
    /// <response code="403">A listener who is not an administrator named no entries.</response>
    /// <response code="404">No podcast the caller can see has that id.</response>
    /// <returns>Accepted, with the podcast's standing when entries were asked for.</returns>
    [HttpPost("{itemId}/Fetch")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> FetchPodcastNow(
        [FromRoute, Required] Guid itemId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PodcastFetchRequest? request)
    {
        var podcast = VisiblePodcast(itemId);
        if (podcast is null)
        {
            return NotFound();
        }

        var administrator = User.IsInRole(UserRoles.Administrator);
        var entries = request?.Entries ?? Array.Empty<PodcastWantedEntry>();
        if (!administrator)
        {
            // A listener asks for episodes; fetching everything due, and trying
            // again what was given up on, is the administrator's.
            if (entries.Length == 0)
            {
                return Forbid();
            }

            if (entries.Length > MostEntriesAListenerAsksFor)
            {
                return BadRequest("Ask for at most " + MostEntriesAListenerAsksFor.ToString(System.Globalization.CultureInfo.InvariantCulture) + " episodes at once.");
            }

            if (entries.Any(asked => asked is null || asked.Folder is not null || asked.Name is not null))
            {
                return BadRequest("Where an episode goes and what it is called are the podcast's routes' to say.");
            }
        }

        if (entries.Length > 0)
        {
            if (entries.Any(asked => asked is null || string.IsNullOrWhiteSpace(asked.Id)))
            {
                return BadRequest("Every entry asked for needs its id.");
            }

            try
            {
                var status = await _fetcher.AskForAsync(podcast, entries, User.GetUserId(), administrator, HttpContext.RequestAborted).ConfigureAwait(false);
                return Accepted(administrator ? status : ForListener(status));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        _fetcher.FetchSoon(podcast, retryGivenUp: true);
        return Accepted();
    }

    /// <summary>
    /// The podcast with this id, if the caller can see it.
    /// </summary>
    /// <summary>
    /// A show's status with nothing in it a listener should not see: no feed address, no feed list, no routes, no
    /// errors. A donor feed's address is a password.
    /// </summary>
    /// <param name="status">The full status.</param>
    /// <returns>The listener's part of it.</returns>
    private static PodcastFetchStatus ForListener(PodcastFetchStatus status)
    {
        return new PodcastFetchStatus
        {
            ItemId = status.ItemId,
            Name = status.Name,
            Created = status.Created,
            Subscribed = status.Subscribed,
            InFeed = status.InFeed,
            OnDisk = status.OnDisk,
            Pending = status.Pending,
            Fetching = status.Fetching,
        };
    }

    /// <summary>
    /// Who is calling, or null for a call made with an API key, which is nobody.
    /// </summary>
    /// <returns>The caller's user id, or null.</returns>
    private Guid? Caller()
    {
        var userId = User.GetUserId();
        return userId.IsEmpty() ? null : userId;
    }

    /// <summary>
    /// Whether any session is playing the show or one of its episodes, paused included: a paused player keeps its file open.
    /// </summary>
    /// <param name="podcast">The show.</param>
    /// <returns>True when someone is.</returns>
    private bool SomeoneIsPlaying(Podcast podcast)
    {
        var inside = string.IsNullOrEmpty(podcast.Path) ? null : podcast.Path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var session in _sessionManager.Sessions)
        {
            if (session.NowPlayingItem is not { } playing)
            {
                continue;
            }

            if (playing.Id.Equals(podcast.Id))
            {
                return true;
            }

            if (inside is not null && _libraryManager.GetItemById(playing.Id)?.Path is { } path && path.StartsWith(inside, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private Podcast? VisiblePodcast(Guid itemId)
    {
        var userId = User.GetUserId();
        var user = userId.IsEmpty() ? null : _userManager.GetUserById(userId);
        return _libraryManager.GetItemById<Podcast>(itemId, user);
    }

    /// <summary>
    /// A folder of the podcast's, relative to the podcast's own: empty for the podcast's own folder; null when the id names no folder inside it.
    /// </summary>
    private string? FolderWithin(Podcast podcast, Guid folderId)
    {
        if (folderId.Equals(podcast.Id))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(podcast.Path)
            || _libraryManager.GetItemById(folderId) is not Folder { Path: { Length: > 0 } path })
        {
            return null;
        }

        var relative = Path.GetRelativePath(Path.GetFullPath(podcast.Path), Path.GetFullPath(path));
        return relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null
            : relative;
    }
}

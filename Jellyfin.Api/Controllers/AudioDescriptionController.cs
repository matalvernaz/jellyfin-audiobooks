using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.ModelBinders;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// The audio description controller.
/// </summary>
/// <remarks>
/// Its own controller for the reason <see cref="AudioBooksController"/> gives: a new file costs
/// nothing to rebase and a changed constructor on a busy one does.
/// </remarks>
[Authorize]
[Route("")]
[Tags("AudioDescription")]
public class AudioDescriptionController : BaseJellyfinApiController
{
    /// <summary>
    /// How many folders one call will measure. A television library's described shelf is 25 on the
    /// server this was built for; the ceiling is here so a malformed caller cannot turn one request
    /// into an unbounded id list.
    /// </summary>
    private const int MaximumFolders = 150;

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IItemRepository _itemRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioDescriptionController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="itemRepository">Instance of the <see cref="IItemRepository"/> interface.</param>
    public AudioDescriptionController(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IItemRepository itemRepository)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _itemRepository = itemRepository;
    }

    /// <summary>
    /// Gets how much of each named folder is audio described.
    /// </summary>
    /// <param name="ids">The folders to measure. Ones this user cannot see are left out.</param>
    /// <param name="userId">Optional. The user whose visibility applies.</param>
    /// <response code="200">Coverage returned.</response>
    /// <response code="400">More folders asked for than this will answer.</response>
    /// <returns>One row per measurable folder.</returns>
    /// <remarks>
    /// A shelf of described shows has to say which are described throughout and which carry one
    /// episode of 173, and the item listing cannot answer it: it reports whether a show has any
    /// description, not how much. Asking per show is the wrong shape -- the described predicate
    /// scans every media stream title and costs the same whatever it is scoped to -- so this
    /// answers for a whole shelf at once.
    /// </remarks>
    [HttpGet("AudioDescription/Coverage")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<IReadOnlyList<DescribedFolderCount>> GetAudioDescriptionCoverage(
        [FromQuery, Required, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] Guid[] ids,
        [FromQuery] Guid? userId)
    {
        if (ids.Length > MaximumFolders)
        {
            // Said rather than trimmed. A truncated answer looks like a shelf where the shows past
            // some invisible point simply have no description, which is a worse thing to show a
            // listener than an error.
            return BadRequest($"at most {MaximumFolders} folders can be measured at once");
        }

        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty() ? null : _userManager.GetUserById(userId.Value);

        // Each folder is checked on its own rather than the whole request refused for one bad id:
        // this only ever reveals how many episodes something has, and a shelf that loses its
        // fractions is worse than a shelf missing one of them. An empty id is dropped here too --
        // ILibraryManager.GetItemById throws on one, which turned a stray comma into a 400.
        var visible = ids
            .Where(id => !id.IsEmpty())
            .Select(id => _libraryManager.GetItemById(id))
            .Where(item => item is not null && (user is null || item.IsVisibleStandalone(user)))
            .Select(item => item!.Id)
            .ToArray();

        return Ok(_itemRepository.GetAudioDescriptionCoverage(visible));
    }
}

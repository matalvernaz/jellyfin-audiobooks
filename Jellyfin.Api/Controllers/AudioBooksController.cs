using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.ModelBinders;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// The audiobooks controller.
/// </summary>
/// <remarks>
/// Its own controller rather than an endpoint on <c>AudioController</c>, which
/// carries only streaming and has none of these services injected. A new file
/// costs nothing to rebase; a changed constructor on a busy one does.
/// </remarks>
[Tags("AudioBook")]
public class AudioBooksController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IDtoService _dtoService;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioBooksController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="dtoService">Instance of the <see cref="IDtoService"/> interface.</param>
    public AudioBooksController(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IDtoService dtoService)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _dtoService = dtoService;
    }

    /// <summary>
    /// Gets the parts of a book split across several files, after the first.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="userId">Optional. Filter by user id, and attach user data.</param>
    /// <param name="fields">Optional. The fields to return. All of them when unstated, which is what every caller before this parameter existed relied on.</param>
    /// <param name="enableImages">Optional. Include image information.</param>
    /// <param name="enableUserData">Optional. Include user data.</param>
    /// <param name="imageTypeLimit">Optional. The max number of images to return, per image type.</param>
    /// <param name="enableImageTypes">Optional. The image types to include.</param>
    /// <response code="200">Additional parts returned.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="QueryResult{BaseItemDto}"/> with the parts, in playing order.</returns>
    /// <remarks>
    /// The first part is the book item itself and is deliberately not repeated
    /// here. Its length is the book's runtime less the sum of these, which is
    /// exact, and it is already streamable by the book's own id.
    ///
    /// These parts are owned items, so an ordinary <c>/Items</c> query filters
    /// them out by design. This is how a client reaches them.
    /// </remarks>
    [HttpGet("{itemId}/AdditionalParts")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<QueryResult<BaseItemDto>> GetAdditionalParts(
        [FromRoute, Required] Guid itemId,
        [FromQuery] Guid? userId,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ItemFields[] fields,
        [FromQuery] bool? enableImages,
        [FromQuery] bool? enableUserData,
        [FromQuery] int? imageTypeLimit,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ImageType[] enableImageTypes)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);

        if (_libraryManager.GetItemById<BaseItem>(itemId, user) is not AudioBook audioBook)
        {
            return NotFound();
        }

        // A bare `new DtoOptions()` means every field, every image and every
        // user-data row. Faithfully copied from VideosController, where a
        // stacked video has two or three parts -- here a 237-part audiobook
        // answered in 1,217,343 bytes, and this call sits in front of playback.
        // The caller that needs two fields per part can now ask for two.
        var dtoOptions = new DtoOptions { Fields = fields }
            .AddAdditionalDtoOptions(enableImages, enableUserData, imageTypeLimit, enableImageTypes);

        var parts = audioBook.GetAdditionalParts(user);
        if (parts.Count != audioBook.AdditionalParts.Length)
        {
            // A shortened list changes the inferred length of part one and every
            // saved position thereafter. Report an incomplete book explicitly.
            return StatusCode(StatusCodes.Status409Conflict, "The book has missing or unavailable parts.");
        }

        var items = parts
            .Select(i => _dtoService.GetBaseItemDto(i, dtoOptions, user, audioBook))
            .ToArray();

        return new QueryResult<BaseItemDto>(items);
    }

    /// <summary>
    /// Gets every book in the series this book belongs to, in display order.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="userId">Optional. Filter by user id, and attach user data.</param>
    /// <param name="fields">Optional. Fields needed by the caller.</param>
    /// <response code="200">Books in the series returned; empty when the book is not in one.</response>
    /// <response code="404">Item not found.</response>
    /// <returns>A <see cref="QueryResult{BaseItemDto}"/> with the series, in order.</returns>
    /// <remarks>
    /// The book asked about is included. Clients must use IndexNumber for reading order,
    /// skip alternate editions at the same number, and never autoplay an unnumbered book. Order is series
    /// position with the unnumbered books last, by name: Audible writes "0.5"
    /// and "1-4" for prequels and omnibuses, and those have no honest integer,
    /// so they carry no position at all.
    ///
    /// Not in a series is an empty result rather than an error, because for a
    /// client showing a detail screen that is an answer, not a failure.
    /// </remarks>
    [HttpGet("{itemId}/Series")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<QueryResult<BaseItemDto>> GetSeries(
        [FromRoute, Required] Guid itemId,
        [FromQuery] Guid? userId,
        [FromQuery, ModelBinder(typeof(CommaDelimitedCollectionModelBinder))] ItemFields[] fields)
    {
        userId = RequestHelpers.GetUserId(User, userId);
        var user = userId.IsNullOrEmpty()
            ? null
            : _userManager.GetUserById(userId.Value);

        if (_libraryManager.GetItemById<BaseItem>(itemId, user) is not AudioBook audioBook)
        {
            return NotFound();
        }

        var seriesKey = audioBook.FindSeriesPresentationUniqueKey();
        if (string.IsNullOrEmpty(seriesKey))
        {
            return new QueryResult<BaseItemDto>();
        }

        var dtoOptions = new DtoOptions { Fields = fields };

        var books = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.AudioBook],
            SeriesPresentationUniqueKey = seriesKey,
            Recursive = true,
            DtoOptions = dtoOptions
        })
            .OfType<AudioBook>()
            .Where(book => user is null || book.IsVisibleStandalone(user))
            .OrderBy(b => b.IndexNumber ?? int.MaxValue)
            .ThenBy(b => b.SortName, StringComparer.OrdinalIgnoreCase)
            .Select(b => _dtoService.GetBaseItemDto(b, dtoOptions, user))
            .ToArray();

        return new QueryResult<BaseItemDto>(books);
    }
}

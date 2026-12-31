using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Controllers;
using Jellyfin.Api.Models.ConversionDtos;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Conversions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// The smaller copies' routes: a signed-in user's own (an API key refused), access to the item checked again at every
/// request (403 without it, as /Items/{id}/Download), somebody else's id 404, nothing unfinished served, and the file
/// answer run through ASP.NET's own file result: its length, a strong entity tag that stays the same, ranges (206) and
/// a range outside the file (416), and a fetch that reached the end marking the copy fetched.
/// </summary>
public sealed class ConversionsControllerTests : IDisposable
{
    private const string ETag = "\"0123456789abcdef0123456789abcdef\"";

    private readonly Mock<IConversions> _conversions = new();
    private readonly Mock<ILibraryManager> _library = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly User _listener = new("listener", "auth-provider", "reset-provider");
    private readonly User _noDownloads = new("no-downloads", "auth-provider", "reset-provider");
    private readonly Film _film = new() { Id = Guid.NewGuid(), Name = "Film" };
    private readonly Song _song = new() { Id = Guid.NewGuid(), Name = "Song" };
    private readonly Guid _copyId = Guid.NewGuid();
    private readonly string _file = Path.Combine(Path.GetTempPath(), "conversion-file-" + Guid.NewGuid().ToString("N") + ".mkv");
    private readonly byte[] _bytes = Enumerable.Range(0, 1000).Select(value => (byte)value).ToArray();

    public ConversionsControllerTests()
    {
        _listener.AddDefaultPermissions();
        _noDownloads.AddDefaultPermissions();
        _noDownloads.SetPermission(PermissionKind.EnableContentDownloading, false);
        File.WriteAllBytes(_file, _bytes);
        foreach (var user in new[] { _listener, _noDownloads })
        {
            _users.Setup(x => x.GetUserById(user.Id)).Returns(user);
            _library.Setup(x => x.GetItemById<BaseItem>(_film.Id, user)).Returns(_film);
            _library.Setup(x => x.GetItemById<BaseItem>(_song.Id, user)).Returns(_song);
        }

        _conversions.Setup(x => x.Profiles()).Returns(new[] { new ConversionProfileInfo { Profile = ConversionProfile.Smaller } });
        _conversions.Setup(x => x.Get(_listener.Id, _copyId)).Returns(() => Ready());
        _conversions.Setup(x => x.Get(_noDownloads.Id, _copyId)).Returns(() => Ready());
        _conversions.Setup(x => x.GetFile(_listener.Id, _copyId)).Returns(new ConversionFile(_file, _bytes.Length, ETag, new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc), "Film (Smaller).mkv"));
        _conversions.Setup(x => x.RequestAsync(It.IsAny<User>(), It.IsAny<Video>(), It.IsAny<string>(), It.IsAny<ConversionProfile>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConversionInfo { Id = _copyId, ItemId = _film.Id, State = ConversionState.Queued });
    }

    public void Dispose()
    {
        File.Delete(_file);
    }

    private ConversionInfo Ready(ConversionState state = ConversionState.Ready) => new() { Id = _copyId, ItemId = _film.Id, State = state, Bytes = _bytes.Length, ETag = ETag };

    private ConversionsController Controller(Guid? userId, HttpContext? context = null)
    {
        var claims = new List<Claim>();
        if (userId is { } id)
        {
            claims.Add(new Claim(InternalClaimTypes.UserId, id.ToString("N")));
        }
        else
        {
            claims.Add(new Claim(InternalClaimTypes.IsApiKey, "true"));
        }

        var http = context ?? new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        return new ConversionsController(_conversions.Object, _library.Object, _users.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
    }

    private static int? Status(IActionResult result) => result switch
    {
        ObjectResult objectResult => objectResult.StatusCode,
        StatusCodeResult statusResult => statusResult.StatusCode,
        ForbidResult => StatusCodes.Status403Forbidden,
        _ => null,
    };

    private ConversionRequest Request(Guid itemId) => new() { ItemId = itemId, MediaSourceId = "abc", Profile = ConversionProfile.Smaller, PushToken = "ab12" };

    /// <summary>Runs the file answer the way ASP.NET does, with the request's headers, into a buffer; the response's completion callbacks are kept to run by hand.</summary>
    private async Task<(DefaultHttpContext Context, byte[] Body, RecordingResponse Response)> Fetch(string? range = null, string? ifRange = null, string method = "GET")
    {
        var response = new RecordingResponse();
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(response);
        var body = new MemoryStream();
        context.Response.Body = body;
        context.Request.Method = method;
        if (range is not null)
        {
            context.Request.Headers.Range = range;
        }

        if (ifRange is not null)
        {
            context.Request.Headers.IfRange = ifRange;
        }

        var result = Assert.IsType<FileStreamResult>(Controller(_listener.Id, context).GetConversionFile(_copyId));
        await new FileStreamResultExecutor(NullLoggerFactory.Instance).ExecuteAsync(new ActionContext(context, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()), result);
        return (context, body.ToArray(), response);
    }

    [Fact]
    public async Task AnApiKeyIsNobodysAndIsRefused()
    {
        var controller = Controller(null);

        Assert.IsType<ForbidResult>((await controller.RequestConversion(Request(_film.Id), CancellationToken.None)).Result);
        Assert.IsType<ForbidResult>(controller.GetConversion(_copyId).Result);
        Assert.IsType<ForbidResult>(controller.GetConversionFile(_copyId));
        Assert.IsType<ForbidResult>(controller.ReleaseConversion(_copyId));
        _conversions.Verify(x => x.RequestAsync(It.IsAny<User>(), It.IsAny<Video>(), It.IsAny<string>(), It.IsAny<ConversionProfile>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Without download permission every route but letting go is 403, checked again at each request, not only when asking.</summary>
    [Fact]
    public async Task WithoutDownloadPermissionEveryRouteIsForbidden()
    {
        var controller = Controller(_noDownloads.Id);

        Assert.Equal(403, Status((await controller.RequestConversion(Request(_film.Id), CancellationToken.None)).Result!));
        Assert.Equal(403, Status(controller.GetConversion(_copyId).Result!));
        Assert.Equal(403, Status(controller.GetConversionFile(_copyId)));
        _conversions.Verify(x => x.GetFile(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);
    }

    /// <summary>The listener lost sight of the item after asking (a library taken away): the copy they hold is no longer theirs to read or fetch.</summary>
    [Fact]
    public async Task AnItemTheUserCannotSeeIsForbiddenEvenWithACopyHeld()
    {
        _library.Setup(x => x.GetItemById<BaseItem>(_film.Id, _listener)).Returns((BaseItem?)null);
        var controller = Controller(_listener.Id);

        Assert.Equal(403, Status((await controller.RequestConversion(Request(_film.Id), CancellationToken.None)).Result!));
        Assert.Equal(403, Status(controller.GetConversion(_copyId).Result!));
        Assert.Equal(403, Status(controller.GetConversionFile(_copyId)));
    }

    [Fact]
    public void SomebodyElsesIdIsNotFound()
    {
        var other = Guid.NewGuid();
        var controller = Controller(_listener.Id);

        Assert.IsType<NotFoundResult>(controller.GetConversion(other).Result);
        Assert.IsType<NotFoundResult>(controller.GetConversionFile(other));
        Assert.IsType<NotFoundResult>(controller.ReleaseConversion(other));
    }

    [Fact]
    public async Task ARequestIsAccepted()
    {
        var answer = await Controller(_listener.Id).RequestConversion(Request(_film.Id), CancellationToken.None);

        var accepted = Assert.IsType<ObjectResult>(answer.Result);
        Assert.Equal(202, accepted.StatusCode);
        Assert.Equal(_copyId, Assert.IsType<ConversionInfo>(accepted.Value).Id);
        _conversions.Verify(x => x.RequestAsync(_listener, _film, "abc", ConversionProfile.Smaller, "ab12", It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A refusal from the service reaches the listener as its sentence alone. ArgumentException.Message ends in
    /// " (Parameter 'mediaSourceId')" when a parameter is named, and that was being sent too.
    /// </summary>
    [Fact]
    public async Task ARefusalIsItsSentenceAlone()
    {
        var parameter = "mediaSourceId";
        _conversions.Setup(x => x.RequestAsync(It.IsAny<User>(), It.IsAny<Video>(), It.IsAny<string>(), It.IsAny<ConversionProfile>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArgumentException("That version is not one of this item's.", parameter));

        var answer = await Controller(_listener.Id).RequestConversion(Request(_film.Id), CancellationToken.None);

        Assert.Equal("That version is not one of this item's.", Assert.IsType<BadRequestObjectResult>(answer.Result).Value);
    }

    /// <summary>A refusal that names no parameter is passed on exactly as it was made.</summary>
    [Fact]
    public async Task ARefusalNamingNoParameterIsPassedOnAsItIs()
    {
        _conversions.Setup(x => x.RequestAsync(It.IsAny<User>(), It.IsAny<Video>(), It.IsAny<string>(), It.IsAny<ConversionProfile>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ArgumentException("That version's file is not on the server right now."));

        var answer = await Controller(_listener.Id).RequestConversion(Request(_film.Id), CancellationToken.None);

        Assert.Equal("That version's file is not on the server right now.", Assert.IsType<BadRequestObjectResult>(answer.Result).Value);
    }

    [Fact]
    public async Task BooksAndMusicDownloadAsTheyAre()
    {
        var answer = await Controller(_listener.Id).RequestConversion(Request(_song.Id), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(answer.Result);
    }

    [Fact]
    public async Task SomethingMissingIsABadRequest()
    {
        var controller = Controller(_listener.Id);

        Assert.IsType<BadRequestObjectResult>((await controller.RequestConversion(new ConversionRequest { ItemId = _film.Id, Profile = ConversionProfile.Smaller }, CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.RequestConversion(new ConversionRequest { ItemId = _film.Id, MediaSourceId = "abc" }, CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.RequestConversion(new ConversionRequest { MediaSourceId = "abc", Profile = ConversionProfile.Smaller }, CancellationToken.None)).Result);
    }

    [Fact]
    public async Task AServerThatMakesNoCopiesSaysSo()
    {
        _conversions.Setup(x => x.Profiles()).Returns((IReadOnlyList<ConversionProfileInfo>?)null);

        var answer = await Controller(_listener.Id).RequestConversion(Request(_film.Id), CancellationToken.None);

        Assert.Equal("This server does not make smaller copies.", Assert.IsType<NotFoundObjectResult>(answer.Result).Value);
    }

    /// <summary>A copy still being made is 409, and its file is not even looked for: the .part is never served.</summary>
    [Fact]
    public void ACopyNotReadyYetIsNeverServed()
    {
        _conversions.Setup(x => x.Get(_listener.Id, _copyId)).Returns(Ready(ConversionState.Converting));

        Assert.IsType<ConflictObjectResult>(Controller(_listener.Id).GetConversionFile(_copyId));
        _conversions.Verify(x => x.GetFile(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task TheWholeFileHasItsLengthAndAStrongEntityTagThatStaysTheSame()
    {
        var first = await Fetch();
        var second = await Fetch();

        Assert.Equal(200, first.Context.Response.StatusCode);
        Assert.Equal(_bytes, first.Body);
        Assert.Equal(_bytes.Length, first.Context.Response.ContentLength);
        Assert.Equal(ETag, first.Context.Response.Headers.ETag.ToString());
        Assert.DoesNotContain("W/", first.Context.Response.Headers.ETag.ToString(), StringComparison.Ordinal);
        Assert.Equal(first.Context.Response.Headers.ETag.ToString(), second.Context.Response.Headers.ETag.ToString());
        Assert.Equal("bytes", first.Context.Response.Headers.AcceptRanges.ToString());
        Assert.Equal("video/x-matroska", first.Context.Response.ContentType);
    }

    [Fact]
    public async Task ARangeIsPartialContent()
    {
        var (context, body, _) = await Fetch("bytes=100-199");

        Assert.Equal(206, context.Response.StatusCode);
        Assert.Equal("bytes 100-199/1000", context.Response.Headers.ContentRange.ToString());
        Assert.Equal(_bytes.Skip(100).Take(100), body);
        Assert.Equal(ETag, context.Response.Headers.ETag.ToString());
    }

    /// <summary>A resumed download names the entity tag it had: the same tag resumes, so the phone never splices two files.</summary>
    [Fact]
    public async Task AResumeWithTheSameEntityTagIsPartialAndAnotherTagGetsTheWholeFile()
    {
        var same = await Fetch("bytes=900-", ETag);
        var other = await Fetch("bytes=900-", "\"ffffffffffffffffffffffffffffffff\"");

        Assert.Equal(206, same.Context.Response.StatusCode);
        Assert.Equal(_bytes.Skip(900), same.Body);
        Assert.Equal(200, other.Context.Response.StatusCode);
        Assert.Equal(_bytes, other.Body);
    }

    [Fact]
    public async Task ARangeOutsideTheFileIsNotSatisfiable()
    {
        var (context, body, _) = await Fetch("bytes=5000-6000");

        Assert.Equal(416, context.Response.StatusCode);
        Assert.Equal("bytes */1000", context.Response.Headers.ContentRange.ToString());
        Assert.Empty(body);
    }

    /// <summary>A fetch that reached the end, whole or the last range of a resumed one, starts the copy's keeping time; one that stopped short does not.</summary>
    [Fact]
    public async Task OnlyAFetchThatReachedTheEndMarksTheCopyFetched()
    {
        var part = await Fetch("bytes=0-499");
        await part.Response.Complete();
        _conversions.Verify(x => x.MarkFetched(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);

        var rest = await Fetch("bytes=500-");
        await rest.Response.Complete();
        _conversions.Verify(x => x.MarkFetched(_listener.Id, _copyId), Times.Once);

        var whole = await Fetch();
        await whole.Response.Complete();
        _conversions.Verify(x => x.MarkFetched(_listener.Id, _copyId), Times.Exactly(2));
    }

    [Fact]
    public async Task AHeadRequestDoesNotMarkItFetched()
    {
        var (context, body, response) = await Fetch(method: "HEAD");
        await response.Complete();

        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal(_bytes.Length, context.Response.ContentLength);
        Assert.Empty(body);
        _conversions.Verify(x => x.MarkFetched(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public void AFileThatIsNotTheOneRecordedIsNotServed()
    {
        File.WriteAllBytes(_file, new byte[10]);

        Assert.IsType<NotFoundResult>(Controller(_listener.Id).GetConversionFile(_copyId));
    }

    /// <summary>
    /// The copy is held for as long as the answer sends its file: the hold the service gave is ended only when the
    /// stream is disposed, which ASP.NET does once the answer is written, whole, ranged or HEAD.
    /// </summary>
    [Fact]
    public async Task TheCopyIsHeldUntilItsFileIsDoneWith()
    {
        var lease = new LeaseSpy();
        _conversions.Setup(x => x.GetFile(_listener.Id, _copyId)).Returns(new ConversionFile(_file, _bytes.Length, ETag, new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc), "Film (Smaller).mkv") { Lease = lease });

        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(new RecordingResponse());
        var result = Assert.IsType<FileStreamResult>(Controller(_listener.Id, context).GetConversionFile(_copyId));
        Assert.Equal(0, lease.Disposed);
        await result.FileStream.DisposeAsync();
        Assert.Equal(1, lease.Disposed);

        var headLease = new LeaseSpy();
        _conversions.Setup(x => x.GetFile(_listener.Id, _copyId)).Returns(new ConversionFile(_file, _bytes.Length, ETag, new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc), "Film (Smaller).mkv") { Lease = headLease });
        await Fetch(method: "HEAD");
        Assert.True(headLease.Disposed > 0, "a HEAD answer kept the copy held");
    }

    /// <summary>A file that cannot be served (wrong size, or gone) lets the copy go at once.</summary>
    [Fact]
    public void AFileThatCannotBeServedLetsTheCopyGoAtOnce()
    {
        var wrongSize = new LeaseSpy();
        _conversions.Setup(x => x.GetFile(_listener.Id, _copyId)).Returns(new ConversionFile(_file, _bytes.Length + 1, ETag, new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc), "Film (Smaller).mkv") { Lease = wrongSize });
        Assert.IsType<NotFoundResult>(Controller(_listener.Id).GetConversionFile(_copyId));
        Assert.Equal(1, wrongSize.Disposed);

        var gone = new LeaseSpy();
        _conversions.Setup(x => x.GetFile(_listener.Id, _copyId)).Returns(new ConversionFile(_file + ".gone", _bytes.Length, ETag, new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc), "Film (Smaller).mkv") { Lease = gone });
        Assert.IsType<NotFoundResult>(Controller(_listener.Id).GetConversionFile(_copyId));
        Assert.Equal(1, gone.Disposed);
    }

    /// <summary>
    /// Any other failure opening the file (on the network share an I/O or access error; here a folder where the file
    /// should be) still lets the copy go before the exception goes on: a hold kept would keep the copy from ever being
    /// taken for room or let go until a restart.
    /// </summary>
    [Fact]
    public void AFileThatFailsToOpenForAnyReasonLetsTheCopyGo()
    {
        var lease = new LeaseSpy();
        var folder = Path.GetDirectoryName(_file)!;
        _conversions.Setup(x => x.GetFile(_listener.Id, _copyId)).Returns(new ConversionFile(folder, _bytes.Length, ETag, new DateTime(2026, 11, 3, 18, 0, 0, DateTimeKind.Utc), "Film (Smaller).mkv") { Lease = lease });

        Assert.ThrowsAny<Exception>(() => Controller(_listener.Id).GetConversionFile(_copyId));
        Assert.Equal(1, lease.Disposed);
    }

    [Fact]
    public void LettingGoIsTheCallersOwn()
    {
        _conversions.Setup(x => x.Release(_listener.Id, _copyId)).Returns(true);

        Assert.IsType<NoContentResult>(Controller(_listener.Id).ReleaseConversion(_copyId));
        _conversions.Verify(x => x.Release(_listener.Id, _copyId), Times.Once);
    }

    /// <summary>A film whose file the tests do not need: downloadable without asking the media source manager.</summary>
    private sealed class LeaseSpy : IDisposable
    {
        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    private sealed class Film : Movie
    {
        public override bool CanDownload() => true;
    }

    /// <summary>Music, which is never made smaller.</summary>
    private sealed class Song : Audio
    {
        public override bool CanDownload() => true;
    }

    /// <summary>A response that keeps its completion callbacks, so a test can run them as the server would after the answer.</summary>
    private sealed class RecordingResponse : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _completed = new();

        public override void OnCompleted(Func<object, Task> callback, object state) => _completed.Add((callback, state));

        public async Task Complete()
        {
            foreach (var (callback, state) in _completed)
            {
                await callback(state);
            }
        }
    }
}

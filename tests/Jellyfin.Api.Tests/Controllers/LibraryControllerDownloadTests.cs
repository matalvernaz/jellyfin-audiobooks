using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Controllers;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// /Items/{id}/Download, its answer run through ASP.NET's own file result: a strong entity tag that stays the same while
/// the file does, so a download that was cut off can carry on where it stopped; the whole file again once it is a
/// different one; and one line in the activity log for one download, however many pieces it took.
/// </summary>
public sealed class LibraryControllerDownloadTests : IDisposable
{
    private readonly Mock<ILibraryManager> _library = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly Mock<IActivityManager> _activity = new();
    private readonly User _listener = new("listener", "auth-provider", "reset-provider");
    private readonly string _file = Path.Combine(Path.GetTempPath(), "download-" + Guid.NewGuid().ToString("N") + ".mkv");
    private readonly byte[] _bytes = Enumerable.Range(0, 1000).Select(value => (byte)value).ToArray();
    private readonly DownloadableEpisode _episode;
    private readonly IMediaSourceManager _mediaSourcesBefore = BaseItem.MediaSourceManager;

    public LibraryControllerDownloadTests()
    {
        var mediaSources = new Mock<IMediaSourceManager>();
        mediaSources.Setup(x => x.GetPathProtocol(It.IsAny<string>())).Returns(MediaProtocol.File);
        BaseItem.MediaSourceManager = mediaSources.Object;

        File.WriteAllBytes(_file, _bytes);
        _episode = new DownloadableEpisode { Id = Guid.NewGuid(), Name = "Episode", Path = _file };
        _listener.AddDefaultPermissions();
        _listener.SetPermission(PermissionKind.EnableContentDownloading, true);
        _users.Setup(x => x.GetUserById(_listener.Id)).Returns(_listener);
        _library.Setup(x => x.GetItemById<BaseItem>(_episode.Id, It.IsAny<User?>())).Returns(_episode);
    }

    public void Dispose()
    {
        BaseItem.MediaSourceManager = _mediaSourcesBefore;
        File.Delete(_file);
    }

    private async Task<(HttpResponse Response, byte[] Body)> Fetch(string? range = null, string? ifRange = null)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new List<Claim> { new(InternalClaimTypes.UserId, _listener.Id.ToString("N")) }, "Test")),
        };
        var body = new MemoryStream();
        context.Response.Body = body;
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.Range = range;
        context.Request.Headers.IfRange = ifRange;

        var localization = new Mock<ILocalizationManager>();
        localization.Setup(x => x.GetServerLocalizedString(It.IsAny<string>())).Returns("{0} {1}");
        var controller = new LibraryController(
            Mock.Of<IProviderManager>(),
            Mock.Of<ISimilarItemsManager>(),
            _library.Object,
            _users.Object,
            Mock.Of<ICollectionManager>(),
            Mock.Of<IDtoService>(),
            _activity.Object,
            localization.Object,
            Mock.Of<ILibraryMonitor>(),
            NullLogger<LibraryController>.Instance,
            Mock.Of<IServerConfigurationManager>())
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };

        var result = Assert.IsType<PhysicalFileResult>(await controller.GetDownload(_episode.Id));
        await new PhysicalFileResultExecutor(NullLoggerFactory.Instance).ExecuteAsync(new ActionContext(context, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()), result);
        return (context.Response, body.ToArray());
    }

    private async Task<string> TagOfTheWholeFile()
    {
        var (response, _) = await Fetch();
        var tag = response.Headers.ETag.ToString();
        Assert.Matches("^\"[0-9a-f]+-[0-9a-f]+\"$", tag);
        return tag;
    }

    private void DownloadsNoted(int times)
        => _activity.Verify(x => x.CreateAsync(It.Is<ActivityLog>(entry => entry.Type == "UserDownloadingContent")), Times.Exactly(times));

    [Fact]
    public async Task TheWholeFileComesWithAStrongEntityTagThatStaysTheSame()
    {
        var tag = await TagOfTheWholeFile();
        var (again, body) = await Fetch();

        Assert.Equal(StatusCodes.Status200OK, again.StatusCode);
        Assert.Equal(_bytes, body);
        Assert.Equal(_bytes.Length, again.ContentLength);
        Assert.Equal("bytes", again.Headers.AcceptRanges.ToString());
        Assert.Equal(tag, again.Headers.ETag.ToString());
        Assert.Contains(Path.GetFileName(_file), again.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADownloadThatWasCutOffCarriesOnWhereItStopped()
    {
        var tag = await TagOfTheWholeFile();

        var (rest, body) = await Fetch("bytes=400-", tag);

        Assert.Equal(StatusCodes.Status206PartialContent, rest.StatusCode);
        Assert.Equal("bytes 400-999/1000", rest.Headers.ContentRange.ToString());
        Assert.Equal(_bytes.Skip(400), body);
        Assert.Equal(tag, rest.Headers.ETag.ToString());
    }

    [Theory]
    [InlineData(1000, true)] // written again, the same length
    [InlineData(1200, false)] // another length, the time put back
    public async Task AFileThatIsNoLongerTheSameIsSentWhole(int length, bool laterTime)
    {
        var tag = await TagOfTheWholeFile();
        var written = File.GetLastWriteTimeUtc(_file);
        var other = Enumerable.Repeat((byte)7, length).ToArray();
        await File.WriteAllBytesAsync(_file, other, TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(_file, laterTime ? written.AddSeconds(1) : written);

        var (again, body) = await Fetch("bytes=400-", tag);

        Assert.Equal(StatusCodes.Status200OK, again.StatusCode);
        Assert.Equal(other, body);
        Assert.NotEqual(tag, again.Headers.ETag.ToString());
        DownloadsNoted(2);
    }

    [Fact]
    public async Task ADownloadInPiecesIsNotedOnce()
    {
        var tag = await TagOfTheWholeFile();

        await Fetch("bytes=400-", tag);
        await Fetch("bytes=700-", tag);
        await Fetch("bytes=900-");

        DownloadsNoted(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bytes=0-")]
    [InlineData("bytes=0-499")]
    [InlineData("bytes=-500")]
    public async Task ADownloadFromTheStartIsNotedEachTime(string? range)
    {
        await Fetch(range);
        await Fetch(range);

        DownloadsNoted(2);
    }

    [Fact]
    public async Task TheTagFollowsALinkToTheFileItself()
    {
        var tag = await TagOfTheWholeFile();
        var link = _file + ".link";
        File.CreateSymbolicLink(link, _file);
        try
        {
            _episode.Path = link;
            var (linked, body) = await Fetch();

            Assert.Equal(_bytes, body);
            Assert.Equal(tag, linked.Headers.ETag.ToString());
        }
        finally
        {
            File.Delete(link);
        }
    }

    private sealed class DownloadableEpisode : Episode
    {
        public override bool CanDownload() => true;
    }
}

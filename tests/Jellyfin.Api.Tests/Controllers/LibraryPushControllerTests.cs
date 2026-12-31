using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Controllers;
using Jellyfin.Api.Models.PodcastDtos;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Model.LibraryNotices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// The library notice routes (the notifications plan, Part 4, 2026-10-31): a signed-in user's own switches, the
/// describing service's report an administrator's, an API key nobody, and 404 wherever the server does not send them.
/// </summary>
public class LibraryPushControllerTests
{
    private readonly Mock<ILibraryNotices> _notices = new();
    private readonly Guid _listener = Guid.NewGuid();

    public LibraryPushControllerTests()
    {
        _notices.Setup(x => x.IsOffered).Returns(true);
    }

    private LibraryPushController Controller(Guid? userId)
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

        return new LibraryPushController(_notices.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) } },
        };
    }

    /// <summary>A signed-in user reads their own switches.</summary>
    [Fact]
    public void AUserReadsTheirOwnSwitches()
    {
        var theirs = new LibraryPushSwitches { Films = true };
        _notices.Setup(x => x.SwitchesOf(_listener)).Returns(theirs);

        Assert.Same(theirs, Controller(_listener).GetLibraryPush().Value);
    }

    /// <summary>A change is passed on as it came, so the switches it leaves out keep their values.</summary>
    [Fact]
    public void AChangeIsPassedOnAsItCame()
    {
        var change = new LibraryPushSwitchesUpdate { Episodes = true };

        Assert.IsType<NoContentResult>(Controller(_listener).SetLibraryPush(change));
        _notices.Verify(x => x.SetSwitches(_listener, change), Times.Once);
    }

    /// <summary>Every episode on its own is a switch a change can name by itself.</summary>
    [Fact]
    public void EveryEpisodeOnItsOwnCanBeChangedAlone()
    {
        var change = new LibraryPushSwitchesUpdate { EachEpisode = true };

        Assert.IsType<NoContentResult>(Controller(_listener).SetLibraryPush(change));
        _notices.Verify(x => x.SetSwitches(_listener, change), Times.Once);
    }

    /// <summary>The describing service's paths are passed on beside its ids, which may be none.</summary>
    [Fact]
    public async Task AReportsPathsArePassedOn()
    {
        var counts = new LibraryNoticeResult { Told = 1, Sent = 1 };
        _notices.Setup(x => x.AnnounceDescribedAsync(
            It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 0),
            It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { "/media/movies/Dune (2021)/Dune (2021).mkv" })),
            "Dune: described.",
            It.IsAny<CancellationToken>())).ReturnsAsync(counts);

        var answer = await Controller(null).AnnounceDescribed(new DescribedNoticeRequest { Paths = new[] { "/media/movies/Dune (2021)/Dune (2021).mkv" }, Summary = "Dune: described." });

        Assert.Same(counts, answer.Value);
    }

    /// <summary>A change that names no switch is refused with the reason, and changes nothing.</summary>
    [Fact]
    public void AChangeNamingNoSwitchIsRefused()
    {
        var refused = Assert.IsType<BadRequestObjectResult>(Controller(_listener).SetLibraryPush(new LibraryPushSwitchesUpdate()));

        Assert.Contains("at least one switch", (string)refused.Value!, StringComparison.Ordinal);
        _notices.Verify(x => x.SetSwitches(It.IsAny<Guid>(), It.IsAny<LibraryPushSwitchesUpdate>()), Times.Never);
    }

    /// <summary>An API key is nobody: it has no switches to read or change.</summary>
    [Fact]
    public void AnApiKeyHasNoSwitches()
    {
        var controller = Controller(null);

        Assert.IsType<ForbidResult>(controller.GetLibraryPush().Result);
        Assert.IsType<ForbidResult>(controller.SetLibraryPush(new LibraryPushSwitchesUpdate { Films = true }));
        _notices.Verify(x => x.SetSwitches(It.IsAny<Guid>(), It.IsAny<LibraryPushSwitchesUpdate>()), Times.Never);
    }

    /// <summary>
    /// A server that does not send library notices (no notification key, or their mode Off) says so with a 404 on every
    /// route, which the app reads as "hide these switches"; nothing is read, changed or sent.
    /// </summary>
    [Fact]
    public async Task AServerThatDoesNotSendThemHasNoneToOffer()
    {
        _notices.Setup(x => x.IsOffered).Returns(false);

        Assert.IsType<NotFoundObjectResult>(Controller(_listener).GetLibraryPush().Result);
        Assert.IsType<NotFoundObjectResult>(Controller(_listener).SetLibraryPush(new LibraryPushSwitchesUpdate { Films = true }));
        Assert.IsType<NotFoundObjectResult>((await Controller(null).AnnounceDescribed(new DescribedNoticeRequest { ItemIds = new[] { Guid.NewGuid() }, Summary = "Done." })).Result);
        _notices.Verify(x => x.SwitchesOf(It.IsAny<Guid>()), Times.Never);
        _notices.Verify(x => x.SetSwitches(It.IsAny<Guid>(), It.IsAny<LibraryPushSwitchesUpdate>()), Times.Never);
        _notices.Verify(x => x.AnnounceDescribedAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// The describing service's report is counted back; a report it cannot use is a 400 with the reason, and one naming
    /// nothing in the library a 400 that says so.
    /// </summary>
    [Fact]
    public async Task AReportIsToldOrRefusedForWhatItIs()
    {
        var item = Guid.NewGuid();
        var counts = new LibraryNoticeResult { Told = 2, Sent = 3 };
        _notices.Setup(x => x.AnnounceDescribedAsync(It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { item })), It.Is<IReadOnlyList<string>>(paths => paths.Count == 0), "Bluey: described.", It.IsAny<CancellationToken>())).ReturnsAsync(counts);
        var controller = Controller(null);

        Assert.Same(counts, (await controller.AnnounceDescribed(new DescribedNoticeRequest { ItemIds = new[] { item }, Summary = "Bluey: described." })).Value);

        _notices.Setup(x => x.AnnounceDescribedAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((LibraryNoticeResult?)null);
        var nothing = Assert.IsType<BadRequestObjectResult>((await controller.AnnounceDescribed(new DescribedNoticeRequest { ItemIds = new[] { item }, Summary = "Gone." })).Result);
        Assert.Equal("None of those items is in the library.", nothing.Value);

        _notices.Setup(x => x.AnnounceDescribedAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new ArgumentException("The summary must be a sentence."));
        var bad = Assert.IsType<BadRequestObjectResult>((await controller.AnnounceDescribed(new DescribedNoticeRequest { ItemIds = new[] { item } })).Result);
        Assert.Contains("must be a sentence", (string)bad.Value!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Only the describing service's report needs an administrator (or an API key); the switches need a signed-in user;
    /// settings that cannot be read answer 503 as the podcast switches do. The rehearsal checks the policy on a real server.
    /// </summary>
    [Fact]
    public void OnlyTheReportNeedsAnAdministrator()
    {
        var elevated = typeof(LibraryPushController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes<AuthorizeAttribute>().Any(attribute => attribute.Policy == Policies.RequiresElevation))
            .Select(method => method.Name);

        Assert.Equal(new[] { nameof(LibraryPushController.AnnounceDescribed) }, elevated);
        Assert.Contains(typeof(LibraryPushController).GetCustomAttributes<AuthorizeAttribute>(), attribute => attribute.Policy is null);
        Assert.Contains(typeof(LibraryPushController).GetCustomAttributes(true), attribute => attribute is Jellyfin.Api.Attributes.PodcastPushUnavailableAttribute);
    }
}

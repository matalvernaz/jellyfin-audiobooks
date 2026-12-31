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
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// The push endpoints of the EchoFin contract (2026-10-09): a signed-in user's own devices and choices, 404 for a show the
/// caller cannot see, an API key (nobody) refused, and the test an administrator's.
/// </summary>
public class PodcastPushControllerTests
{
    private readonly Mock<IPodcastPush> _push = new();
    private readonly Mock<ILibraryManager> _library = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly User _listener = new("listener", "auth-provider", "reset-provider");
    private readonly Podcast _visible = new() { Id = Guid.NewGuid(), Name = "Visible" };
    private readonly Podcast _hidden = new() { Id = Guid.NewGuid(), Name = "Hidden" };

    public PodcastPushControllerTests()
    {
        _push.Setup(x => x.IsAvailable).Returns(true);
        _users.Setup(x => x.GetUserById(_listener.Id)).Returns(_listener);
        _library.Setup(x => x.GetItemById<Podcast>(_visible.Id, _listener)).Returns(_visible);
        _library.Setup(x => x.GetItemById<Podcast>(_hidden.Id, _listener)).Returns((Podcast?)null);
    }

    private PodcastPushController Controller(Guid? userId)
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

        return new PodcastPushController(_push.Object, _library.Object, _users.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) } },
        };
    }

    /// <summary>
    /// A server whose key is not set up says it has no notifications (404), so the app offers no switch that would
    /// never ring; nothing is registered or chosen (review 2026-10-29).
    /// </summary>
    [Fact]
    public void AServerThatCannotSendHasNoNotificationsToOffer()
    {
        _push.Setup(x => x.IsAvailable).Returns(false);
        var controller = Controller(_listener.Id);

        Assert.IsType<NotFoundObjectResult>(controller.RegisterPushDevice(new PodcastPushDeviceRequest { Token = "ab12", Environment = "sandbox" }));
        Assert.IsType<NotFoundObjectResult>(controller.GetPodcastPush(_visible.Id).Result);
        Assert.IsType<NotFoundObjectResult>(controller.SetPodcastPush(_visible.Id, new PodcastPushNotify { Notify = true }));
        Assert.IsType<NotFoundObjectResult>(controller.GetPodcastPushShows().Result);
        _push.Verify(x => x.RegisterDevice(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        _push.Verify(x => x.SetNotifying(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>()), Times.Never);
    }

    /// <summary>Settings that cannot be read or saved answer 503 with the reason, not a bare 500.</summary>
    [Fact]
    public void UnreadableSettingsAnswerUnavailable()
    {
        var filter = new Jellyfin.Api.Attributes.PodcastPushUnavailableAttribute();
        var context = new Microsoft.AspNetCore.Mvc.Filters.ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()),
            new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>())
        {
            Exception = new PodcastPushUnavailableException("The notification settings on the server cannot be read. Try again later."),
        };

        filter.OnException(context);

        Assert.True(context.ExceptionHandled);
        var answer = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, answer.StatusCode);
        Assert.Equal("The notification settings on the server cannot be read. Try again later.", answer.Value);
        Assert.Contains(typeof(PodcastPushController).GetCustomAttributes(true), attribute => attribute is Jellyfin.Api.Attributes.PodcastPushUnavailableAttribute);
    }

    [Fact]
    public void ADeviceIsRegisteredUnderTheCaller()
    {
        var result = Controller(_listener.Id).RegisterPushDevice(new PodcastPushDeviceRequest { Token = "ab12", Environment = "sandbox", DeviceName = "iPhone" });

        Assert.IsType<NoContentResult>(result);
        _push.Verify(x => x.RegisterDevice(_listener.Id, "ab12", "sandbox", "iPhone"), Times.Once);
    }

    [Fact]
    public void ATokenTheServiceRefusesIsABadRequest()
    {
        _push.Setup(x => x.RegisterDevice(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>())).Throws(new ArgumentException("The token must be hexadecimal, 16 to 400 digits."));

        var result = Controller(_listener.Id).RegisterPushDevice(new PodcastPushDeviceRequest { Token = "zz", Environment = "production" });

        Assert.Equal("The token must be hexadecimal, 16 to 400 digits.", Assert.IsType<BadRequestObjectResult>(result).Value);
    }

    [Fact]
    public void SigningOutForgetsTheCallersDevice()
    {
        Assert.IsType<NoContentResult>(Controller(_listener.Id).RemovePushDevice(new PodcastPushDeviceRequest { Token = "ab12" }));
        _push.Verify(x => x.RemoveDevice(_listener.Id, "ab12"), Times.Once);
    }

    [Fact]
    public void TheChoiceIsReadAndSetForAShowTheCallerCanSee()
    {
        _push.Setup(x => x.IsNotifying(_listener.Id, _visible.Id)).Returns(true);
        var controller = Controller(_listener.Id);

        Assert.True(controller.GetPodcastPush(_visible.Id).Value!.Notify);
        Assert.IsType<NoContentResult>(controller.SetPodcastPush(_visible.Id, new PodcastPushNotify { Notify = false }));
        _push.Verify(x => x.SetNotifying(_listener.Id, _visible.Id, false), Times.Once);
    }

    [Fact]
    public void AShowTheCallerCannotSeeIsNotFound()
    {
        var controller = Controller(_listener.Id);

        Assert.IsType<NotFoundResult>(controller.GetPodcastPush(_hidden.Id).Result);
        Assert.IsType<NotFoundResult>(controller.SetPodcastPush(_hidden.Id, new PodcastPushNotify { Notify = true }));
        Assert.IsType<NotFoundResult>(controller.GetPodcastPush(Guid.NewGuid()).Result);
        _push.Verify(x => x.SetNotifying(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>()), Times.Never);
    }

    /// <summary>
    /// The app's list of switches (2026-10-31): every show the caller is told about and can still see, by name, sorted;
    /// one hidden from them, or gone from the library before the store was tidied, is left out.
    /// </summary>
    [Fact]
    public void TheListNamesTheShowsTheCallerIsToldAboutAndCanSee()
    {
        var another = new Podcast { Id = Guid.NewGuid(), Name = "Another show" };
        var gone = Guid.NewGuid();
        _library.Setup(x => x.GetItemById<Podcast>(another.Id, _listener)).Returns(another);
        _library.Setup(x => x.GetItemById<Podcast>(gone, _listener)).Returns((Podcast?)null);
        _push.Setup(x => x.ShowsOf(_listener.Id)).Returns([_visible.Id, _hidden.Id, gone, another.Id]);

        var shows = Controller(_listener.Id).GetPodcastPushShows().Value!.Shows;

        Assert.Equal(new[] { (another.Id, "Another show"), (_visible.Id, "Visible") }, shows.Select(show => (show.Id, show.Name)));
    }

    [Fact]
    public async Task AnApiKeyIsNobodyAndIsRefusedEverywhere()
    {
        var controller = Controller(null);

        Assert.IsType<ForbidResult>(controller.RegisterPushDevice(new PodcastPushDeviceRequest { Token = "ab12", Environment = "production" }));
        Assert.IsType<ForbidResult>(controller.RemovePushDevice(new PodcastPushDeviceRequest { Token = "ab12" }));
        Assert.IsType<ForbidResult>(controller.GetPodcastPush(_visible.Id).Result);
        Assert.IsType<ForbidResult>(controller.SetPodcastPush(_visible.Id, new PodcastPushNotify { Notify = true }));
        Assert.IsType<ForbidResult>(controller.GetPodcastPushShows().Result);
        Assert.IsType<ForbidResult>((await controller.SendTestPush()).Result);
        _push.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheTestGoesToTheCallersOwnDevices()
    {
        _push.Setup(x => x.SendTestAsync(_listener.Id, It.IsAny<CancellationToken>())).ReturnsAsync(new PodcastPushTestResult { Sent = 2, Failed = 1, Dropped = 0 });

        var result = (await Controller(_listener.Id).SendTestPush()).Value!;

        Assert.Equal((2, 1, 0), (result.Sent, result.Failed, result.Dropped));
    }

    /// <summary>Only the test and a service's notices are an administrator's; the rehearsal checks the policy against a real server.</summary>
    [Fact]
    public void OnlyTheTestAndNoticesNeedAnAdministrator()
    {
        var elevated = typeof(PodcastPushController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes<AuthorizeAttribute>().Any(attribute => attribute.Policy == Policies.RequiresElevation))
            .Select(method => method.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(new[] { nameof(PodcastPushController.NotifyUser), nameof(PodcastPushController.SendTestPush) }, elevated);
        Assert.Contains(typeof(PodcastPushController).GetCustomAttributes<AuthorizeAttribute>(), attribute => attribute.Policy is null);
    }

    private static PushNotice RequestNotice() => new() { Title = "Request approved", Body = "Alex approved Dune.", Kind = "requests" };

    /// <summary>
    /// A service's notice is delivered and counted (request notices contract, 2026-10-30); a server that cannot send
    /// says so as for episodes (404 with its sentence), a user it does not have is a plain 404, and a notice it does
    /// not send is a 400 with the reason.
    /// </summary>
    [Fact]
    public async Task ANoticeIsDeliveredOrRefusedForWhatItIs()
    {
        var user = Guid.NewGuid();
        var counts = new PushNoticeResult { Sent = 2 };
        _push.Setup(x => x.NotifyUserAsync(user, It.IsAny<PushNotice>(), It.IsAny<CancellationToken>())).ReturnsAsync(counts);
        var controller = Controller(null);

        Assert.Same(counts, (await controller.NotifyUser(user, RequestNotice())).Value);

        _push.Setup(x => x.NotifyUserAsync(user, It.IsAny<PushNotice>(), It.IsAny<CancellationToken>())).ReturnsAsync((PushNoticeResult?)null);
        var nobody = Assert.IsType<NotFoundObjectResult>((await controller.NotifyUser(user, RequestNotice())).Result);
        Assert.Equal("No such user.", nobody.Value);

        _push.Setup(x => x.NotifyUserAsync(user, It.IsAny<PushNotice>(), It.IsAny<CancellationToken>())).ThrowsAsync(new ArgumentException("A notice needs a title."));
        var bad = Assert.IsType<BadRequestObjectResult>((await controller.NotifyUser(user, RequestNotice())).Result);
        Assert.Contains("needs a title", (string)bad.Value!, StringComparison.Ordinal);

        _push.Setup(x => x.IsAvailable).Returns(false);
        var unavailable = Assert.IsType<NotFoundObjectResult>((await controller.NotifyUser(user, RequestNotice())).Result);
        Assert.Contains("does not send", (string)unavailable.Value!, StringComparison.Ordinal);
    }
}

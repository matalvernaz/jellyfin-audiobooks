using Jellyfin.Api.Controllers;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Controller.Podcasts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// The settings this fork adds: a value the server refuses is refused with which one and its range, anything else is
/// saved, and only an administrator reads or changes them.
/// </summary>
public class ForkConfigurationControllerTests
{
    private readonly Mock<IServerConfigurationManager> _configuration = new();

    private ForkConfigurationController Controller() => new(_configuration.Object);

    /// <summary>A library notice number out of range is a 400 that says which and its range, and nothing is saved.</summary>
    [Fact]
    public void ALibraryNoticeNumberOutOfRangeIsRefusedWithItsReason()
    {
        var refused = Assert.IsType<BadRequestObjectResult>(Controller().UpdateLibraryNoticeConfiguration(new LibraryNoticeConfiguration { ShowHoldHours = 200 }));

        Assert.Equal("ShowHoldHours must be from 0 to 168.", refused.Value);
        NothingWasSaved();
    }

    /// <summary>One in range is saved under its key.</summary>
    [Fact]
    public void ALibraryNoticeConfigurationInRangeIsSaved()
    {
        var sent = new LibraryNoticeConfiguration { ShowHoldHours = 6 };

        Assert.IsType<NoContentResult>(Controller().UpdateLibraryNoticeConfiguration(sent));

        _configuration.Verify(x => x.SaveConfiguration(LibraryNoticeConfigurationStore.StoreKey, sent), Times.Once);
    }

    /// <summary>A smaller copies folder or number the server refuses is a 400 that says which, as the library notices' are.</summary>
    /// <param name="folder">The folder sent.</param>
    /// <param name="capGigabytes">The cap sent.</param>
    /// <param name="reason">What the answer must say.</param>
    [Theory]
    [InlineData("copies", 50, "Folder must be a full path, or empty for no smaller copies.")]
    [InlineData("/copies", 0, "CapGigabytes must be from 1 to 10000.")]
    public void ASmallerCopiesValueOutOfRangeIsRefusedWithItsReason(string folder, int capGigabytes, string reason)
    {
        var refused = Assert.IsType<BadRequestObjectResult>(Controller().UpdateConversionConfiguration(new ConversionConfiguration { Folder = folder, CapGigabytes = capGigabytes }));

        Assert.Equal(reason, refused.Value);
        NothingWasSaved();
    }

    /// <summary>The podcasts' settings are saved under their key.</summary>
    [Fact]
    public void ThePodcastConfigurationIsSaved()
    {
        var sent = new PodcastFetchConfiguration { MostPerPass = 5 };

        Assert.IsType<NoContentResult>(Controller().UpdatePodcastConfiguration(sent));

        _configuration.Verify(x => x.SaveConfiguration(PodcastFetchConfigurationStore.Key, sent), Times.Once);
    }

    /// <summary>Reading is an administrator's too: a private feed's address is in there.</summary>
    [Fact]
    public void OnlyAnAdministratorReadsOrChangesThem()
    {
        var rule = Assert.IsType<AuthorizeAttribute>(Assert.Single(typeof(ForkConfigurationController).GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)));

        Assert.Equal(Policies.RequiresElevation, rule.Policy);
    }

    private void NothingWasSaved()
        => _configuration.Verify(x => x.SaveConfiguration(It.IsAny<string>(), It.IsAny<object>()), Times.Never);
}

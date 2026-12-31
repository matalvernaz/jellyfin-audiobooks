using System;
using System.Text.Json;
using Jellyfin.Api.Controllers;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// A named configuration the server refuses (fork): the library notices' and the smaller copies' values are refused with
/// which one and its range, where the middleware would answer any other refusal with no reason at all; other
/// configurations are left to it.
/// </summary>
public class ConfigurationControllerTests
{
    private readonly Mock<IServerConfigurationManager> _configuration = new();

    private ConfigurationController Controller() => new(_configuration.Object, Mock.Of<IMediaEncoder>());

    /// <summary>A library notice number out of range is a 400 that says which and its range.</summary>
    [Fact]
    public void ALibraryNoticeNumberOutOfRangeIsRefusedWithItsReason()
    {
        _configuration.Setup(x => x.GetConfigurationType(LibraryNoticeConfigurationStore.StoreKey)).Returns(typeof(LibraryNoticeConfiguration));
        _configuration.Setup(x => x.SaveConfiguration(LibraryNoticeConfigurationStore.StoreKey, It.IsAny<object>()))
            .Callback<string, object>((_, value) => new LibraryNoticeConfigurationStore().Validate(new LibraryNoticeConfiguration(), value));
        using var body = JsonDocument.Parse("{\"Mode\":\"On\",\"ShowHoldHours\":200}");

        var refused = Assert.IsType<BadRequestObjectResult>(Controller().UpdateNamedConfiguration(LibraryNoticeConfigurationStore.StoreKey, body));

        Assert.Equal("ShowHoldHours must be from 0 to 168.", refused.Value);
    }

    /// <summary>One in range is saved as before.</summary>
    [Fact]
    public void ALibraryNoticeConfigurationInRangeIsSaved()
    {
        _configuration.Setup(x => x.GetConfigurationType(LibraryNoticeConfigurationStore.StoreKey)).Returns(typeof(LibraryNoticeConfiguration));
        using var body = JsonDocument.Parse("{\"Mode\":\"On\",\"ShowHoldHours\":6}");

        Assert.IsType<NoContentResult>(Controller().UpdateNamedConfiguration(LibraryNoticeConfigurationStore.StoreKey, body));
        _configuration.Verify(x => x.SaveConfiguration(LibraryNoticeConfigurationStore.StoreKey, It.Is<object>(value => ((LibraryNoticeConfiguration)value).ShowHoldHours == 6)), Times.Once);
    }

    /// <summary>A smaller copies folder or number the server refuses is a 400 that says which, as the library notices' are.</summary>
    /// <param name="json">The configuration sent.</param>
    /// <param name="reason">What the answer must say.</param>
    [Theory]
    [InlineData("{\"Folder\":\"copies\"}", "Folder must be a full path, or empty for no smaller copies.")]
    [InlineData("{\"Folder\":\"/copies\",\"CapGigabytes\":0}", "CapGigabytes must be from 1 to 10000.")]
    public void ASmallerCopiesValueOutOfRangeIsRefusedWithItsReason(string json, string reason)
    {
        _configuration.Setup(x => x.GetConfigurationType(ConversionConfigurationStore.StoreKey)).Returns(typeof(ConversionConfiguration));
        _configuration.Setup(x => x.SaveConfiguration(ConversionConfigurationStore.StoreKey, It.IsAny<object>()))
            .Callback<string, object>((_, value) => new ConversionConfigurationStore().Validate(new ConversionConfiguration(), value));
        using var body = JsonDocument.Parse(json);

        var refused = Assert.IsType<BadRequestObjectResult>(Controller().UpdateNamedConfiguration(ConversionConfigurationStore.StoreKey, body));

        Assert.Equal(reason, refused.Value);
    }

    /// <summary>Any other configuration's refusal is left to the server's middleware, as upstream has it.</summary>
    [Fact]
    public void AnyOtherConfigurationsRefusalIsLeftAsItWas()
    {
        _configuration.Setup(x => x.GetConfigurationType("encoding")).Returns(typeof(EncodingOptions));
        _configuration.Setup(x => x.SaveConfiguration("encoding", It.IsAny<object>())).Throws(new ArgumentException("Unable to find the transcoding path."));
        using var body = JsonDocument.Parse("{}");

        Assert.Throws<ArgumentException>(() => Controller().UpdateNamedConfiguration("encoding", body));
    }
}

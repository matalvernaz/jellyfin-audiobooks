using System.Collections.Generic;
using Jellyfin.Api.Controllers;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.ClientEvent;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.System;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers
{
    public class SystemControllerTests
    {
        [Fact]
        public void GetLogFile_FileDoesNotExist_ReturnsNotFound()
        {
            var mockFileSystem = new Mock<IFileSystem>();
            mockFileSystem
                .Setup(fs => fs.GetFiles(It.IsAny<string>(), It.IsAny<bool>()))
                .Returns([new() { Name = "file1.txt" }, new() { Name = "file2.txt" }]);

            var controller = new SystemController(
                Mock.Of<ILogger<SystemController>>(),
                Mock.Of<IServerApplicationHost>(),
                Mock.Of<IServerApplicationPaths>(),
                Mock.Of<IServerConfigurationManager>(),
                Mock.Of<IClientEventLogger>(),
                mockFileSystem.Object,
                Mock.Of<INetworkManager>(),
                Mock.Of<ISystemManager>(),
                Mock.Of<IConversions>());

            var result = controller.GetLogFile("DOES_NOT_EXIST.txt");

            Assert.IsType<NotFoundObjectResult>(result);
        }

        /// <summary>
        /// The public info EchoFin reads at sign-in names the sizes of smaller copy the server makes, and leaves them out
        /// when it makes none, so the app shows the choice only where it works.
        /// </summary>
        [Fact]
        public void ThePublicInfoNamesTheSmallerCopiesOnlyWhereTheyAreMade()
        {
            var systemManager = new Mock<ISystemManager>();
            systemManager.Setup(x => x.GetPublicSystemInfo(It.IsAny<HttpRequest>())).Returns(() => new PublicSystemInfo { ServerName = "server" });
            var conversions = new Mock<IConversions>();
            var profiles = new[] { new ConversionProfileInfo { Profile = ConversionProfile.Smaller }, new ConversionProfileInfo { Profile = ConversionProfile.Smallest } };
            conversions.Setup(x => x.Profiles()).Returns(profiles);
            var controller = new SystemController(
                Mock.Of<ILogger<SystemController>>(),
                Mock.Of<IServerApplicationHost>(),
                Mock.Of<IServerApplicationPaths>(),
                Mock.Of<IServerConfigurationManager>(),
                Mock.Of<IClientEventLogger>(),
                Mock.Of<IFileSystem>(),
                Mock.Of<INetworkManager>(),
                systemManager.Object,
                conversions.Object)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };

            Assert.Equal(profiles, controller.GetPublicSystemInfo().Value!.EchoFinConversions);

            conversions.Setup(x => x.Profiles()).Returns((IReadOnlyList<ConversionProfileInfo>?)null);
            Assert.Null(controller.GetPublicSystemInfo().Value!.EchoFinConversions);
        }
    }
}

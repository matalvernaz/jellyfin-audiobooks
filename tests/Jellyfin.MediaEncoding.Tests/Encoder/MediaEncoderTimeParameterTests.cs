using System;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Encoder
{
    public class MediaEncoderTimeParameterTests
    {
        private static MediaEncoder CreateEncoder()
        {
            return new MediaEncoder(
                NullLogger<MediaEncoder>.Instance,
                Mock.Of<IServerConfigurationManager>(),
                Mock.Of<IFileSystem>(),
                Mock.Of<IBlurayExaminer>(),
                Mock.Of<ILocalizationManager>(),
                new Mock<IConfiguration> { DefaultValue = DefaultValue.Mock }.Object,
                Mock.Of<IServerConfigurationManager>());
        }

        [Theory]
        [InlineData(0, 0, 0, 0, "00:00:00.000")]
        [InlineData(0, 5, 3, 250, "00:05:03.250")]
        [InlineData(17, 39, 30, 0, "17:39:30.000")]
        [InlineData(23, 59, 59, 999, "23:59:59.999")]
        [InlineData(24, 0, 0, 0, "24:00:00.000")]
        [InlineData(41, 39, 30, 0, "41:39:30.000")]
        [InlineData(119, 0, 1, 500, "119:00:01.500")]
        public void GetTimeParameter_WritesWholeHours(int hours, int minutes, int seconds, int milliseconds, string expected)
        {
            var time = new TimeSpan(0, hours, minutes, seconds, milliseconds);
            using var encoder = CreateEncoder();

            Assert.Equal(expected, encoder.GetTimeParameter(time));
            Assert.Equal(expected, encoder.GetTimeParameter(time.Ticks));
        }
    }
}

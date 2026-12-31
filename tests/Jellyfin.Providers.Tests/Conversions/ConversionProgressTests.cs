using System;
using MediaBrowser.Providers.Conversions;
using Xunit;

namespace Jellyfin.Providers.Tests.Conversions
{
    /// <summary>
    /// ffmpeg's progress lines read as how far through the source it is, and that as a percentage that only a finished
    /// copy reaches 100.
    /// </summary>
    public class ConversionProgressTests
    {
        [Fact]
        public void OutTimeIsReadInMicroseconds()
        {
            Assert.True(ConversionProgress.TryRead("out_time_us=1500000", out var at));
            Assert.Equal(TimeSpan.FromSeconds(1.5), at);
        }

        [Theory]
        [InlineData("out_time_us=N/A")]
        [InlineData("out_time_ms=1500000")]
        [InlineData("out_time=00:00:01.500000")]
        [InlineData("progress=continue")]
        [InlineData("out_time_us=-5")]
        [InlineData(null)]
        public void OtherLinesGiveNoPosition(string? line)
        {
            Assert.False(ConversionProgress.TryRead(line, out _));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(12, 50)]
        [InlineData(23.9, 99)]
        [InlineData(24, 99)]
        [InlineData(30, 99)]
        public void TheShareOfTheRunningTimeNeverReachesAHundred(double minutes, int percent)
        {
            Assert.Equal(percent, ConversionProgress.Percent(TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(24).Ticks));
        }

        [Fact]
        public void WithoutARunningTimeThereIsNoShare()
        {
            Assert.Equal(0, ConversionProgress.Percent(TimeSpan.FromMinutes(5), null));
        }
    }
}

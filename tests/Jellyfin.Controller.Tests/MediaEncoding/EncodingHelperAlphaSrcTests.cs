using System;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using Xunit;

namespace Jellyfin.Controller.Tests.MediaEncoding
{
    public class EncodingHelperAlphaSrcTests
    {
        [Theory]
        [InlineData(0, 5, 3, @"00\:05\:03\.000")]
        [InlineData(17, 39, 30, @"17\:39\:30\.000")]
        [InlineData(41, 39, 30, @"41\:39\:30\.000")]
        public void GetAlphaSrcFilter_StartsAtTheRequestedTime(int hours, int minutes, int seconds, string expected)
        {
            var state = new EncodingJobInfo(TranscodingJobType.Hls)
            {
                BaseRequest = new BaseEncodingJobOptions
                {
                    StartTimeTicks = new TimeSpan(hours, minutes, seconds).Ticks
                }
            };

            var filter = EncodingHelper.GetAlphaSrcFilter(state, 1920, 1080, null, null, null, null, 25f);

            Assert.Equal($"alphasrc=s=1920x1080:r=25:start='{expected}'", filter);
        }
    }
}

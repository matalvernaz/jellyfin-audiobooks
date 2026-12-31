using System;
using MediaBrowser.Providers.MediaInfo;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo
{
    /// <summary>
    /// The day a podcast episode's tag gives it: none for a tag holding only a year, which ATL reads as midnight on 1 January.
    /// </summary>
    public class AudioFileProberPodcastDateTests
    {
        /// <summary>Magnus Archives' "Expenses" and Zyxx's mailbags: a year in the tag, no day (2026-10-05).</summary>
        [Fact]
        public void AYearAloneIsNoDay()
        {
            Assert.Null(AudioFileProber.PodcastEpisodeTagDate(new DateTime(2020, 1, 1), 2020));
        }

        [Fact]
        public void AFullDateIsKept()
        {
            var day = new DateTime(2020, 8, 13, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(day, AudioFileProber.PodcastEpisodeTagDate(day, 2020));
        }

        /// <summary>A day written out with a time is a day, the first of January included.</summary>
        [Fact]
        public void NewYearsDayWithATimeIsADay()
        {
            var day = new DateTime(2026, 1, 1, 5, 0, 0, DateTimeKind.Utc);
            Assert.Equal(day, AudioFileProber.PodcastEpisodeTagDate(day, 2026));
        }

        /// <summary>The first of January of another year than the tag's says more than the year does.</summary>
        [Fact]
        public void NewYearsDayOfAnotherYearIsADay()
        {
            var day = new DateTime(2018, 1, 1);
            Assert.Equal(day, AudioFileProber.PodcastEpisodeTagDate(day, 2019));
        }

        [Fact]
        public void NoDateAndATagEditorsEmptyValueAreNoDay()
        {
            Assert.Null(AudioFileProber.PodcastEpisodeTagDate(null, 2020));
            Assert.Null(AudioFileProber.PodcastEpisodeTagDate(new DateTime(1, 1, 1), null));
        }
    }
}

using MediaBrowser.Controller.LibraryNotices;
using Xunit;

namespace Jellyfin.Providers.Tests.LibraryNotices
{
    /// <summary>
    /// The library notices' numbers: the hold on a show's next episodes is 12 hours unless set, 0 to a week, refused
    /// out of range with its reason, and a value out of range in a file edited by hand brought back inside it.
    /// </summary>
    public class LibraryNoticeConfigurationTests
    {
        /// <summary>Twelve hours unless set; 0 and a week are in range, either side of them is not, and the reason names it.</summary>
        /// <param name="hours">The hold.</param>
        /// <param name="problem">The reason it is refused, or null.</param>
        [Theory]
        [InlineData(0, null)]
        [InlineData(168, null)]
        [InlineData(-1, "ShowHoldHours must be from 0 to 168.")]
        [InlineData(169, "ShowHoldHours must be from 0 to 168.")]
        public void TheHoldIsFromNoneToAWeek(int hours, string? problem)
        {
            Assert.Equal(12, new LibraryNoticeConfiguration().ShowHoldHours);
            Assert.Equal(problem, new LibraryNoticeConfiguration { ShowHoldHours = hours }.Problem());
        }

        /// <summary>A hold out of range in a file edited by hand is brought back inside it, never refused at run time.</summary>
        [Fact]
        public void AHoldOutOfRangeIsBroughtBackInsideIt()
        {
            Assert.Equal(168, new LibraryNoticeConfiguration { ShowHoldHours = 1000 }.Bounded().ShowHoldHours);
            Assert.Equal(0, new LibraryNoticeConfiguration { ShowHoldHours = -5 }.Bounded().ShowHoldHours);
            Assert.Equal(12, new LibraryNoticeConfiguration().Bounded().ShowHoldHours);
        }
    }
}

using System;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// How an order for the back catalogue is written and read.
    /// </summary>
    public class PodcastBackfillTests
    {
        [Theory]
        [InlineData(null, PodcastBackfillKind.None, 0, "")]
        [InlineData("", PodcastBackfillKind.None, 0, "")]
        [InlineData("new", PodcastBackfillKind.None, 0, "")]
        [InlineData("all", PodcastBackfillKind.All, 0, "all")]
        [InlineData(" ALL ", PodcastBackfillKind.All, 0, "all")]
        [InlineData("latest", PodcastBackfillKind.Latest, 5, "latest:5")]
        [InlineData("latest:12", PodcastBackfillKind.Latest, 12, "latest:12")]
        [InlineData("latest:9999", PodcastBackfillKind.All, 0, "all")]
        public void OrdersRoundTrip(string? text, PodcastBackfillKind kind, int count, string written)
        {
            var order = PodcastBackfill.Parse(text);

            Assert.Equal(kind, order.Kind);
            Assert.Equal(count, order.Count);
            Assert.Equal(written, order.ToString());
        }

        [Theory]
        [InlineData("some")]
        [InlineData("latest:0")]
        [InlineData("latest:-3")]
        [InlineData("latest:five")]
        public void NonsenseIsRefused(string text)
        {
            Assert.False(PodcastBackfill.TryParse(text, out var order));
            Assert.Equal(PodcastBackfillKind.None, order.Kind);
            Assert.Throws<ArgumentException>(() => PodcastBackfill.Parse(text));
        }
    }
}

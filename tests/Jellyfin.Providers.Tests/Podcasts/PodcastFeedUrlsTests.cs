using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// One spelling for one feed, a guard against an address that is plainly a mistake, and a label that gives nothing away.
    /// </summary>
    public class PodcastFeedUrlsTests
    {
        [Theory]
        [InlineData("HTTP://Feeds.Example.invalid/Shows/Abc", "http://feeds.example.invalid/Shows/Abc")]
        [InlineData("  https://feeds.example.invalid:443/a?b=C#d  ", "https://feeds.example.invalid/a?b=C#d")]
        [InlineData("http://feeds.example.invalid:80/a", "http://feeds.example.invalid/a")]
        [InlineData("https://feeds.example.invalid:8443/a", "https://feeds.example.invalid:8443/a")]
        [InlineData("https://User@Feeds.Example.invalid/Token.rss", "https://User@feeds.example.invalid/Token.rss")]
        [InlineData("https://[FE80::1]:8080/x", "https://[fe80::1]:8080/x")]
        [InlineData("not an address", "not an address")]
        public void TheSchemeAndHostAreLowerCasedAndTheRestKept(string given, string canonical)
        {
            Assert.Equal(canonical, PodcastFeedUrls.Canonical(given));
        }

        [Theory]
        [InlineData("https://feeds.example.invalid/a.rss", null)]
        [InlineData("http://reh-feed:8765/public.xml", null)]
        [InlineData("ftp://feeds.example.invalid/a.rss", PodcastFeedUrls.NotAWebAddress)]
        [InlineData("feeds.example.invalid/a.rss", PodcastFeedUrls.NotAWebAddress)]
        [InlineData("http://127.0.0.1/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://localhost/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://nas.local/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://app.localhost/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://192.168.1.20:8096/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://10.0.0.5/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://172.20.0.3/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://169.254.1.1/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://[::1]/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://[fe80::1]/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://[fd00::1]/feed.xml", PodcastFeedUrls.LocalAddress)]
        [InlineData("http://8.8.8.8/feed.xml", null)]
        public void AnAddressThatIsPlainlyAMistakeIsNamed(string url, string? problem)
        {
            Assert.Equal(problem, PodcastFeedUrls.AddressProblem(url));
        }

        [Fact]
        public void TheLabelIsSixHexCharactersTheSameForTheSameAddress()
        {
            var one = PodcastFeedUrls.Fingerprint("https://feeds.example.invalid/one");
            Assert.Equal(6, one.Length);
            Assert.Matches("^[0-9a-f]{6}$", one);
            Assert.Equal(one, PodcastFeedUrls.Fingerprint("https://feeds.example.invalid/one"));
        }

        /// <summary>Two feeds on one host print different labels, so a line about one is not read as the other's.</summary>
        [Fact]
        public void TwoFeedsOnOneHostHaveDifferentLabels()
        {
            Assert.NotEqual(
                PodcastFeedUrls.Fingerprint("https://feeds.example.invalid/one"),
                PodcastFeedUrls.Fingerprint("https://feeds.example.invalid/two"));
        }
    }
}

using System;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The feeds in an OPML file, once each, at any depth, with nothing outside the text read.
    /// </summary>
    public class PodcastOpmlTests
    {
        private const string Nested = """
            <?xml version="1.0" encoding="UTF-8"?>
            <opml version="2.0">
              <head><title>My shows</title></head>
              <body>
                <outline text="Comedy">
                  <outline type="rss" text="Mission to Zyxx" xmlUrl="https://feeds.example.invalid/zyxx" htmlUrl="https://zyxx.example.invalid"/>
                  <outline type="rss" title="Untitled by text" xmlUrl="https://feeds.example.invalid/untitled"/>
                </outline>
                <outline text="A folder with no feed"/>
                <outline text="SCP Archives" xmlurl="HTTPS://Feeds.Example.invalid/scp"/>
                <outline text="SCP again" xmlUrl="https://feeds.example.invalid/scp"/>
              </body>
            </opml>
            """;

        [Fact]
        public void EveryOutlineWithAFeedCountsAtAnyDepthOnceEach()
        {
            var feeds = PodcastOpml.Parse(Nested);

            Assert.Equal(
                new[] { "https://feeds.example.invalid/zyxx", "https://feeds.example.invalid/untitled", "https://feeds.example.invalid/scp" },
                feeds.Select(feed => feed.Url).ToArray());
            Assert.Equal("Mission to Zyxx", feeds[0].Title);
            Assert.Equal("Untitled by text", feeds[1].Title);
            Assert.Equal("SCP Archives", feeds[2].Title);
        }

        /// <summary>
        /// The title attribute is the feed's own title (OPML 2.0); the text is whatever the app showed, and some apps
        /// fill it with the show's description. A title, where there is one, is the show's name; a blank one is no title.
        /// </summary>
        [Fact]
        public void TheTitleIsTheNameWhereTheTextIsTheShowsDescription()
        {
            var feeds = PodcastOpml.Parse("""
                <opml version="2.0"><body>
                  <outline type="rss" text="&lt;p&gt;Want TED Talks on the go? Every weekday, this feed brings you our latest talks.&lt;/p&gt;" title="TED Talks Daily" xmlUrl="https://feeds.example.invalid/ted"/>
                  <outline type="rss" text="Mission to Zyxx" title=" " xmlUrl="https://feeds.example.invalid/zyxx"/>
                </body></opml>
                """);

            Assert.Equal("TED Talks Daily", feeds[0].Title);
            Assert.Equal("Mission to Zyxx", feeds[1].Title);
        }

        [Fact]
        public void AFileWithNoFeedsIsRefusedInOneSentence()
        {
            var ex = Assert.Throws<ArgumentException>(() => PodcastOpml.Parse("<opml version=\"2.0\"><body><outline text=\"Only folders\"/></body></opml>"));
            Assert.Equal(PodcastOpml.NoFeeds, ex.Message);
        }

        [Fact]
        public void XmlThatIsNotOpmlIsRefusedAsNotOpml()
        {
            var ex = Assert.Throws<ArgumentException>(() => PodcastOpml.Parse("<rss version=\"2.0\"><channel><title>A feed, not a list of feeds</title></channel></rss>"));
            Assert.Equal(PodcastOpml.NoFeeds, ex.Message);
        }

        [Fact]
        public void TextThatIsNotXmlNamesTheLineItStoppedAt()
        {
            var ex = Assert.Throws<ArgumentException>(() => PodcastOpml.Parse("Title,Feed\nZyxx,https://feeds.example.invalid/zyxx\n"));
            Assert.Equal("The file could not be read at line 1.", ex.Message);
        }

        /// <summary>A DTD is never read: an entity it declares could point anywhere, or expand without end.</summary>
        [Fact]
        public void ADocumentTypeDefinitionIsRefused()
        {
            var withDtd = "<?xml version=\"1.0\"?><!DOCTYPE opml [<!ENTITY x \"y\">]><opml><body><outline xmlUrl=\"https://feeds.example.invalid/a\"/></body></opml>";

            var ex = Assert.Throws<ArgumentException>(() => PodcastOpml.Parse(withDtd));
            Assert.StartsWith("The file could not be read at line", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void AFileTooLargeToBeAListOfShowsIsRefused()
        {
            var huge = new string('x', PodcastOpml.MostCharacters + 1);

            var ex = Assert.Throws<ArgumentException>(() => PodcastOpml.Parse(huge));
            Assert.Equal(PodcastOpml.TooLarge, ex.Message);
        }
    }
}

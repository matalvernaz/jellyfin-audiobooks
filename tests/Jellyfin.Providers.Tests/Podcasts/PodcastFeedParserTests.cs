using System;
using System.Linq;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What the parser makes of the ways feeds are actually written.
    /// </summary>
    public class PodcastFeedParserTests
    {
        private const string Feed = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:content="http://purl.org/rss/1.0/modules/content/">
              <channel>
                <title> The Magnus Archives </title>
                <link>https://rustyquill.com/the-magnus-archives</link>
                <language>en</language>
                <description><![CDATA[<p>A weekly horror fiction anthology podcast.</p><p>Make your statement, face your fear.<br/>Recorded by the <b>Magnus Institute</b>, London &amp; beyond.</p>]]></description>
                <itunes:author>Rusty Quill</itunes:author>
                <itunes:type>serial</itunes:type>
                <itunes:image href="https://example.invalid/art.jpg"/>
                <image><url>https://example.invalid/rss.jpg</url></image>
                <itunes:category text="Fiction">
                  <itunes:category text="Drama"/>
                </itunes:category>
                <itunes:category text="Arts &amp; Books"/>
                <category>fiction</category>
                <item>
                  <title>MAG 2 - Do Not Open</title>
                  <guid>mag-2</guid>
                  <enclosure url="https://example.invalid/mag2.mp3" type="audio/mpeg" length="1"/>
                  <pubDate>Fri, 30 Mar 2016 12:00:00 +0000</pubDate>
                  <itunes:duration>21:31</itunes:duration>
                  <itunes:episode>2</itunes:episode>
                  <itunes:season>1</itunes:season>
                  <itunes:episodeType>Full</itunes:episodeType>
                  <itunes:summary>A statement about a coffin.</itunes:summary>
                </item>
                <item>
                  <title>MAG 1 - Angler Fish</title>
                  <guid>mag-1</guid>
                  <enclosure url="https://example.invalid/mag1.mp3" type="audio/mpeg" length="1"/>
                  <pubDate>Thu, 24 Mar 2016 06:00:00 PST</pubDate>
                  <itunes:duration>1:00:07</itunes:duration>
                  <description>The first statement.</description>
                </item>
              </channel>
            </rss>
            """;

        private const string FeedWithExtras = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:podcast="https://podcastindex.org/namespace/1.0" xmlns:psc="http://podlove.org/simple-chapters">
              <channel>
                <title>Show</title>
                <item>
                  <title>One</title>
                  <guid>one</guid>
                  <enclosure url="https://example.invalid/1.mp3" type="audio/mpeg" length="1"/>
                  <description>Short summary.</description>
                  <content:encoded><![CDATA[<p>Full notes with <a href="https://example.invalid/guest">our guest</a>.</p>]]></content:encoded>
                  <podcast:transcript url="https://example.invalid/1.vtt" type="text/vtt" language="en"/>
                  <podcast:transcript url="https://example.invalid/1.html" type="text/html"/>
                  <podcast:chapters url="https://example.invalid/1.json" type="application/json+chapters"/>
                </item>
                <item>
                  <title>Two</title>
                  <guid>two</guid>
                  <enclosure url="https://example.invalid/2.mp3" type="audio/mpeg" length="1"/>
                  <psc:chapters version="1.2">
                    <psc:chapter start="00:00:00.000" title="Intro"/>
                    <psc:chapter start="00:05:30.500" title="Main"/>
                    <psc:chapter start="1:02:03" title="Outro"/>
                  </psc:chapters>
                </item>
              </channel>
            </rss>
            """;

        [Fact]
        public void TheChannelIsRead()
        {
            var feed = PodcastFeedParser.Parse(Feed);

            Assert.Equal("The Magnus Archives", feed.Title);
            Assert.Equal("Rusty Quill", feed.Author);
            Assert.Equal("https://rustyquill.com/the-magnus-archives", feed.Link);
            Assert.Equal("en", feed.Language);
            Assert.True(feed.IsSerial);
            Assert.Equal("https://example.invalid/art.jpg", feed.ImageUrl);
        }

        [Fact]
        public void MarkupInTheDescriptionBecomesMarkdownThatKeepsItsBreaks()
        {
            var feed = PodcastFeedParser.Parse(Feed);

            Assert.Equal(
                "A weekly horror fiction anthology podcast.\n\nMake your statement, face your fear.  \nRecorded by the Magnus Institute, London & beyond.",
                feed.Description);
        }

        /// <summary>
        /// The specification's own authors declare the namespace by its document's
        /// old address, and so do many hosts; Podcasting 2.0's feed carried 205
        /// transcripts the parser read as none (rehearsal 2026-09-30).
        /// </summary>
        [Fact]
        public void TheOlderNamespaceAddressIsTheSameNamespace()
        {
            var feed = PodcastFeedParser.Parse(FeedWithExtras.Replace(
                "xmlns:podcast=\"https://podcastindex.org/namespace/1.0\"",
                "xmlns:podcast=\"https://github.com/Podcastindex-org/podcast-namespace/blob/main/docs/1.0.md\"",
                StringComparison.Ordinal));

            Assert.Equal(2, feed.Episodes[0].Transcripts.Count);
            Assert.Equal("https://example.invalid/1.json", feed.Episodes[0].ChaptersUrl);
        }

        /// <summary>The full show notes win over the summary, and keep their links.</summary>
        [Fact]
        public void ShowNotesComeFromTheFullContentWithTheirLinks()
        {
            var first = PodcastFeedParser.Parse(FeedWithExtras).Episodes[0];

            Assert.Equal("Full notes with [our guest](<https://example.invalid/guest>).", first.Description);
        }

        [Fact]
        public void TranscriptsAndChapterLinksAreRead()
        {
            var first = PodcastFeedParser.Parse(FeedWithExtras).Episodes[0];

            Assert.Equal(2, first.Transcripts.Count);
            Assert.Equal("https://example.invalid/1.vtt", first.Transcripts[0].Url);
            Assert.Equal("text/vtt", first.Transcripts[0].Type);
            Assert.Equal("en", first.Transcripts[0].Language);
            Assert.Equal("https://example.invalid/1.json", first.ChaptersUrl);
            Assert.Empty(first.InlineChapters);
        }

        [Fact]
        public void ChaptersWrittenIntoTheEntryAreRead()
        {
            var second = PodcastFeedParser.Parse(FeedWithExtras).Episodes[1];

            Assert.Equal(new[] { "Intro", "Main", "Outro" }, second.InlineChapters.Select(chapter => chapter.Title));
            Assert.Equal(
                new[] { TimeSpan.Zero, TimeSpan.FromSeconds(330.5), TimeSpan.FromSeconds(3723) },
                second.InlineChapters.Select(chapter => chapter.Start));
            Assert.Empty(second.Transcripts);
            Assert.Null(second.ChaptersUrl);
        }

        /// <summary>Parents and children in feed order, entities decoded, duplicates dropped whatever their case.</summary>
        [Fact]
        public void CategoriesAreFlattened()
        {
            var feed = PodcastFeedParser.Parse(Feed);

            Assert.Equal(new[] { "Fiction", "Drama", "Arts & Books" }, feed.Categories);
        }

        [Fact]
        public void EpisodesAreReadWithTheirDatesAndDurations()
        {
            var feed = PodcastFeedParser.Parse(Feed);

            Assert.Equal(2, feed.Episodes.Count);
            var second = feed.Episodes[0];
            Assert.Equal("MAG 2 - Do Not Open", second.Title);
            Assert.Equal("mag-2", second.Guid);
            Assert.Equal("https://example.invalid/mag2.mp3", second.EnclosureUrl);
            Assert.Equal(new DateTime(2016, 3, 30, 12, 0, 0, DateTimeKind.Utc), second.PublishedAt);
            Assert.Equal(TimeSpan.FromSeconds((21 * 60) + 31), second.Duration);
            Assert.Equal(2, second.EpisodeNumber);
            Assert.Equal(1, second.SeasonNumber);
            Assert.Equal("full", second.EpisodeType);
            Assert.Equal("A statement about a coffin.", second.Description);

            var first = feed.Episodes[1];
            Assert.Null(first.EpisodeType);
            Assert.Equal(TimeSpan.FromSeconds(3607), first.Duration);
            Assert.Equal("The first statement.", first.Description);
        }

        /// <summary>
        /// Two feed habits .NET refuses: a day name that does not match the date
        /// (30 March 2016 was a Wednesday, and the fixture says Friday on purpose),
        /// and an American zone name. Both are dropped rather than losing the date.
        /// </summary>
        [Fact]
        public void AWrongDayNameOrAZoneNameDoesNotLoseTheDate()
        {
            var feed = PodcastFeedParser.Parse(Feed);

            Assert.Equal(new DateTime(2016, 3, 24, 6, 0, 0, DateTimeKind.Utc), feed.Episodes[1].PublishedAt);
            Assert.Equal(new DateTime(2016, 3, 24, 6, 0, 0, DateTimeKind.Utc), feed.EarliestEpisode);
            Assert.Equal(new DateTime(2016, 3, 30, 12, 0, 0, DateTimeKind.Utc), feed.LatestEpisode);
        }

        [Fact]
        public void TheRssImageAndEditorStandInWhenTheItunesTagsAreAbsent()
        {
            const string Sparse = """
                <rss version="2.0"><channel>
                  <title>Sparse</title>
                  <managingEditor>someone@example.invalid (Some One)</managingEditor>
                  <image><url>https://example.invalid/rss.jpg</url></image>
                </channel></rss>
                """;

            var feed = PodcastFeedParser.Parse(Sparse);

            Assert.Equal("Some One", feed.Author);
            Assert.Equal("https://example.invalid/rss.jpg", feed.ImageUrl);
            Assert.Null(feed.Description);
            Assert.False(feed.IsSerial);
            Assert.Empty(feed.Categories);
            Assert.Empty(feed.Episodes);
            Assert.Null(feed.EarliestEpisode);
        }

        [Fact]
        public void SomethingThatIsNotAFeedIsRefused()
        {
            Assert.Throws<FormatException>(() => PodcastFeedParser.Parse("<html><body>Not a feed</body></html>"));
        }

        [Theory]
        [InlineData("3723", 3723)]
        [InlineData("62:03", 3723)]
        [InlineData("1:02:03", 3723)]
        [InlineData("00:00:30", 30)]
        public void DurationsAreReadEitherWay(string text, int seconds)
        {
            Assert.Equal(TimeSpan.FromSeconds(seconds), PodcastFeedParser.ParseDuration(text));
        }

        [Theory]
        [InlineData("")]
        [InlineData("soon")]
        [InlineData("1:2:3:4")]
        [InlineData("-5")]
        [InlineData("1e309")]
        [InlineData("Infinity")]
        [InlineData("NaN")]
        [InlineData("1000000000")]
        [InlineData("99999999:00:00")]
        public void UnreadableDurationsAreNull(string text)
        {
            Assert.Null(PodcastFeedParser.ParseDuration(text));
        }

        /// <summary>One entry's impossible duration used to take the whole feed down with it.</summary>
        [Fact]
        public void AnImpossibleDurationCostsOnlyItself()
        {
            const string Bad = """
                <rss xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd"><channel><title>Show</title>
                <item><title>Bad duration</title><guid>bad</guid><itunes:duration>1e309</itunes:duration></item>
                <item><title>Good duration</title><guid>good</guid><itunes:duration>12:34</itunes:duration></item>
                </channel></rss>
                """;

            var feed = PodcastFeedParser.Parse(Bad);

            Assert.Equal(2, feed.Episodes.Count);
            Assert.Null(feed.Episodes.Single(e => e.Guid == "bad").Duration);
            Assert.Equal(TimeSpan.FromSeconds(754), feed.Episodes.Single(e => e.Guid == "good").Duration);
        }

        [Fact]
        public void AnEnclosuresSizeIsReadAndAPlaceholderIsNone()
        {
            const string Sized = """
                <rss version="2.0"><channel><title>Bonus</title>
                  <item><title>The Derfcast: Advice!</title><guid>a</guid><enclosure url="https://example.invalid/a.mp3" type="audio/mpeg" length="13388877"/></item>
                  <item><title>Placeholder</title><guid>b</guid><enclosure url="https://example.invalid/b.mp3" type="audio/mpeg" length="1"/></item>
                  <item><title>Zero</title><guid>c</guid><enclosure url="https://example.invalid/c.mp3" type="audio/mpeg" length="0"/></item>
                  <item><title>None</title><guid>d</guid><enclosure url="https://example.invalid/d.mp3" type="audio/mpeg"/></item>
                </channel></rss>
                """;

            var feed = PodcastFeedParser.Parse(Sized);

            Assert.Equal(new long?[] { 13388877, null, null, null }, feed.Episodes.Select(episode => episode.EnclosureLength));
        }
    }
}

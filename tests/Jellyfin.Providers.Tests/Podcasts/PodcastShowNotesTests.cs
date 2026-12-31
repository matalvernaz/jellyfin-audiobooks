using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Show notes keep their links and their shape, and nothing in them can pose as Markdown.
    /// </summary>
    public class PodcastShowNotesTests
    {
        [Fact]
        public void ALinkKeepsItsTextAndItsAddress()
        {
            var markdown = PodcastShowNotes.ToMarkdown("<p>With <a href=\"https://example.invalid/guest?a=1&amp;b=2\">our guest</a> today.</p>");

            Assert.Equal("With [our guest](<https://example.invalid/guest?a=1&b=2>) today.", markdown);
        }

        [Fact]
        public void ALinkWhoseTextIsItsAddressIsWrittenOnce()
        {
            var markdown = PodcastShowNotes.ToMarkdown("Site: <a href=\"https://example.invalid/\">https://example.invalid</a>");

            Assert.Equal("Site: <https://example.invalid/>", markdown);
        }

        [Fact]
        public void ABareAddressBecomesALink()
        {
            var markdown = PodcastShowNotes.ToMarkdown("<p>Code SAVE10 at https://example.invalid/shop. Thanks!</p>");

            Assert.Equal("Code SAVE10 at <https://example.invalid/shop>. Thanks!", markdown);
        }

        [Fact]
        public void ParagraphsListsAndBreaksKeepTheirShape()
        {
            var markdown = PodcastShowNotes.ToMarkdown(
                "<p>First.</p><p>Second<br>line two</p><ul><li>One</li><li>Two <a href='https://example.invalid/2'>here</a></li></ul><p>Last.</p>");

            Assert.Equal("First.\n\nSecond  \nline two\n\n- One  \n- Two [here](<https://example.invalid/2>)\n\nLast.", markdown);
        }

        [Fact]
        public void PlainTextKeepsItsOwnLineBreaks()
        {
            var markdown = PodcastShowNotes.ToMarkdown("A summary.\r\n\r\nSecond paragraph\r\nwith a second line. See https://example.invalid/x");

            Assert.Equal("A summary.\n\nSecond paragraph  \nwith a second line. See <https://example.invalid/x>", markdown);
        }

        [Fact]
        public void TextThatLooksLikeMarkdownIsEscaped()
        {
            var markdown = PodcastShowNotes.ToMarkdown("<p># not a heading</p><p>*stars* and_underscores_ and [brackets] 2*3</p><p>1. not a list</p>");

            Assert.Equal("\\# not a heading\n\n\\*stars\\* and\\_underscores\\_ and \\[brackets\\] 2\\*3\n\n1\\. not a list", markdown);
        }

        [Fact]
        public void ScriptsStylesCommentsAndUnsafeLinksAreDropped()
        {
            var markdown = PodcastShowNotes.ToMarkdown(
                "<style>p{}</style><script>alert(1)</script><!-- note --><p>Text <a href=\"javascript:alert(1)\">click</a> and <img src=x> done.</p>");

            Assert.Equal("Text click and done.", markdown);
        }

        [Fact]
        public void EntitiesAreDecodedAndNothingLeavesNull()
        {
            Assert.Equal("Tom & Jerry – \"quoted\"", PodcastShowNotes.ToMarkdown("Tom &amp; Jerry &ndash; &quot;quoted&quot;"));
            Assert.Null(PodcastShowNotes.ToMarkdown("<p>  </p><br/>"));
            Assert.Null(PodcastShowNotes.ToMarkdown(null));
        }

        [Fact]
        public void AMailLinkIsKeptAndOtherAttributesAreIgnored()
        {
            var markdown = PodcastShowNotes.ToMarkdown("<a class=\"x\" href=\"mailto:show@example.invalid\" target=\"_blank\">Email us</a>");

            Assert.Equal("[Email us](<mailto:show@example.invalid>)", markdown);
        }
    }
}

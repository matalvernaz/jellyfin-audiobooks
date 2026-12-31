using System;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Which transcript is chosen, and what each kind becomes.
    /// </summary>
    public class PodcastTranscriptsTests
    {
        private const string Vtt = """
            WEBVTT

            1
            00:00:00.000 --> 00:00:02.500
            <v Alex>Hello and welcome.

            2
            00:00:02.500 --> 00:00:04.000
            This is the show.

            00:00:04.000 --> 00:00:09.000
            <v Sam>Thanks for having me. It's great.

            00:01:02.250 --> 00:01:04.000
            Let's begin.
            """;

        [Fact]
        public void ATimedTranscriptIsPreferredAndThenTheLibrarysLanguage()
        {
            var links = new[]
            {
                new PodcastTranscriptLink("https://example.invalid/t.html", "text/html", "en", null),
                new PodcastTranscriptLink("https://example.invalid/t.vtt", "text/vtt", "fr", null),
                new PodcastTranscriptLink("https://example.invalid/t.srt", "application/x-subrip", "en-GB", null),
            };

            Assert.Equal("https://example.invalid/t.srt", PodcastTranscripts.Choose(links, "en")!.Url);
            Assert.Equal("https://example.invalid/t.vtt", PodcastTranscripts.Choose(links, "fr")!.Url);
            Assert.Null(PodcastTranscripts.Choose(Array.Empty<PodcastTranscriptLink>(), "en"));
        }

        [Fact]
        public void CaptionsBecomeTimedLinesThatBreakOnSpeakerAndSentence()
        {
            var lyrics = PodcastTranscripts.Convert(Vtt, "text/vtt", null);

            Assert.NotNull(lyrics);
            Assert.Equal("lrc", lyrics.Value.Format);
            Assert.Equal(
                "[00:00.00]Alex: Hello and welcome. This is the show.\n" +
                "[00:04.00]Sam: Thanks for having me. It's great.\n" +
                "[01:02.25]Let's begin.\n",
                lyrics.Value.Text);
        }

        [Fact]
        public void SrtTimingsWithCommasAreRead()
        {
            var srt = "1\n00:00:01,000 --> 00:00:03,000\nFirst <i>line</i>.\n\n2\n00:00:12,500 --> 00:00:14,000\nSecond line.\n";

            var lyrics = PodcastTranscripts.Convert(srt, null, "https://example.invalid/ep.srt");

            Assert.Equal("[00:01.00]First line.\n[00:12.50]Second line.\n", lyrics!.Value.Text);
        }

        [Fact]
        public void JsonSegmentsAreReadWithTheirSpeakers()
        {
            const string Json = """
                {"version":"1.0.0","segments":[
                  {"speaker":"Alex","startTime":0.5,"endTime":2,"body":"Hi."},
                  {"speaker":"Alex","startTime":2,"endTime":4,"body":"Welcome back."},
                  {"speaker":"Sam","startTime":4,"endTime":6,"body":"Hi Alex."}
                ]}
                """;

            var lyrics = PodcastTranscripts.Convert(Json, "application/json", null);

            Assert.Equal("[00:00.50]Alex: Hi. Welcome back.\n[00:04.00]Sam: Hi Alex.\n", lyrics!.Value.Text);
        }

        [Fact]
        public void AnHtmlTranscriptBecomesPlainLyrics()
        {
            var lyrics = PodcastTranscripts.Convert("<html><body><p>Hello there.</p><p>Second bit.</p></body></html>", "text/html", null);

            Assert.Equal("txt", lyrics!.Value.Format);
            Assert.Equal("Hello there.\nSecond bit.", lyrics.Value.Text);
        }

        [Fact]
        public void ATimedFormatWithNoCuesIsNothing()
        {
            Assert.Null(PodcastTranscripts.Convert("WEBVTT\n\n", "text/vtt", null));
            Assert.Null(PodcastTranscripts.Convert("not json", "application/json", null));
            Assert.Null(PodcastTranscripts.Convert("   ", "text/plain", null));
        }

        [Fact]
        public void ALongRunOfShortCuesIsCutAtHalfAMinute()
        {
            var builder = new System.Text.StringBuilder("WEBVTT\n\n");
            for (var i = 0; i < 20; i++)
            {
                builder.Append(FormattableString.Invariant($"00:00:{i * 2:00}.000 --> 00:00:{(i * 2) + 1:00}.000\nword{i}\n\n"));
            }

            var lyrics = PodcastTranscripts.Convert(builder.ToString(), "text/vtt", null);

            var lines = lyrics!.Value.Text.TrimEnd('\n').Split('\n');
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("[00:00.00]word0 word1", lines[0], StringComparison.Ordinal);
            Assert.StartsWith("[00:30.00]word15", lines[1], StringComparison.Ordinal);
        }

        [Fact]
        public void SquareBracketsInsideALineCannotPoseAsATag()
        {
            var lyrics = PodcastTranscripts.Convert("WEBVTT\n\n00:00:01.000 --> 00:00:02.000\n[laughter] Right.\n", "text/vtt", null);

            Assert.Equal("[00:01.00](laughter) Right.\n", lyrics!.Value.Text);
        }
    }
}

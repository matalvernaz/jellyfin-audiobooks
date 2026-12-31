using System.Linq;
using MediaBrowser.Providers.MediaInfo;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo
{
    /// <summary>
    /// Whether a podcast file's lyrics tag is a transcript worth keeping or the show notes copied in by an encoder.
    /// </summary>
    public class AudioFileProberShowNotesTests
    {
        /// <summary>Plain-text notes with a cast list: enough lines to pass for a transcript, nowhere near enough words (Oblivity, 55 files live).</summary>
        [Fact]
        public void PlainNotesWithACastListAreNotes()
        {
            const string Notes = """
                A research crew meet their new Commander, and the base is completely safe from falling meteoroids.
                Oblivity is a comedy science fiction audiodrama podcast. Find transcripts, media kit and more at www.oblivitypodcast.com
                Say hello on Twitter, Instagram and Facebook @oblivitypodcast
                If you like what we do, we'd love a quick rating and review.
                101: Incoming
                Cast
                Commander Falconer - Cate Nunn
                First Officer Christy - Hannah Wilmshurst
                Officer Burney - Max Windich
                Officer Lowell - Ashley Hunt
                Orpheus - Guy Grimsley
                The sinister voice - Phil Cotterill
                Creative
                Created by Rob Stringer
                Sound by Joe Carr
                Music by Tom Ashton
                Caution
                This episode contains sound/imagery of warfare. Listener discretion is advised.
                """;

            Assert.True(AudioFileProber.LooksLikeShowNotes(Notes));
        }

        /// <summary>Markup after a blank first line is still markup (Midnight Burger).</summary>
        [Fact]
        public void MarkupAfterABlankLineIsNotes()
        {
            Assert.True(AudioFileProber.LooksLikeShowNotes("\n<p>Boom.</p><p><br></p><p>Cast:</p><p>Verge - Cat Blackard</p>\n"));
        }

        [Fact]
        public void AFewLinesAreNotes()
        {
            Assert.True(AudioFileProber.LooksLikeShowNotes("Statement of Lynne Hammond.\nRecorded by the Magnus Institute.\nContent warnings: isolation."));
        }

        /// <summary>A timed transcript is kept however short it is.</summary>
        [Fact]
        public void ATimedTranscriptIsATranscript()
        {
            var timed = string.Join("\n", Enumerable.Range(0, 10).Select(n => $"[00:{n:00}.00] Line {n} of the transcript."));

            Assert.False(AudioFileProber.LooksLikeShowNotes(timed));
        }

        /// <summary>An untimed transcript is many hundreds of words over many lines.</summary>
        [Fact]
        public void ALongUntimedTranscriptIsATranscript()
        {
            var speech = string.Join("\n", Enumerable.Range(0, 40).Select(n => $"Speaker {n % 2}: " + string.Join(" ", Enumerable.Repeat("word", 15))));

            Assert.False(AudioFileProber.LooksLikeShowNotes(speech));
        }

        [Fact]
        public void ALongUntimedTextOfFewWordsPerLineIsStillNotesWhenShort()
        {
            var notes = string.Join("\n", Enumerable.Range(0, 12).Select(n => $"Credit {n}: Somebody"));

            Assert.True(AudioFileProber.LooksLikeShowNotes(notes));
        }
    }
}

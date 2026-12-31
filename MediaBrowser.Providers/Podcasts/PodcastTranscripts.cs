using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Chooses the best transcript a feed entry offers, and turns it into lyrics Jellyfin can store and serve.
    /// </summary>
    /// <remarks>
    /// Jellyfin already keeps timed text for audio: lyrics, stored as an LRC file
    /// and served line by line with each line's start. A transcript is the same
    /// thing, so that is the form it takes, and every client that can show lyrics
    /// follows a transcript line by line. Caption files come in pieces a few words
    /// long, and some transcripts one word per entry; either is merged into lines
    /// a person reads, starting a new line when the speaker changes, at the end of
    /// a sentence once a line has run a few seconds, and in any case after half a
    /// minute. A transcript with no timings becomes plain lyrics, read in one piece.
    /// </remarks>
    public static partial class PodcastTranscripts
    {
        /// <summary>
        /// The format of a timed transcript once converted.
        /// </summary>
        public const string TimedFormat = "lrc";

        /// <summary>
        /// The format of an untimed transcript once converted.
        /// </summary>
        public const string UntimedFormat = "txt";

        /// <summary>
        /// A line ends past this many characters for the same reason.
        /// </summary>
        private const int MostLineCharacters = 400;

        /// <summary>
        /// A line shorter than this does not end at a sentence break; it runs on into the next.
        /// </summary>
        private static readonly TimeSpan _shortestLine = TimeSpan.FromSeconds(6);

        /// <summary>
        /// A line ends here even mid-sentence, so no single line becomes a paragraph.
        /// </summary>
        private static readonly TimeSpan _longestLine = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The transcript types in the order they are preferred: timed ones first, since only those can follow playback.
        /// </summary>
        private static readonly string[] _preferredTypes =
        {
            "text/vtt",
            "application/x-subrip",
            "application/srt",
            "text/srt",
            "application/json",
            "text/html",
            "text/plain",
        };

        private enum TranscriptKind
        {
            Vtt,
            Srt,
            Json,
            Html,
            Text,
        }

        /// <summary>
        /// Chooses the transcript to use.
        /// </summary>
        /// <param name="links">Every transcript the entry offers.</param>
        /// <param name="language">The library's language, such as "en"; transcripts in it are preferred.</param>
        /// <returns>The best one, or null when there is none.</returns>
        public static PodcastTranscriptLink? Choose(IReadOnlyList<PodcastTranscriptLink> links, string? language)
        {
            ArgumentNullException.ThrowIfNull(links);

            return links
                .Where(link => !string.IsNullOrWhiteSpace(link.Url))
                .OrderBy(link => LanguageMatches(link.Language, language) ? 0 : 1)
                .ThenBy(link => Rank(KindOf(link.Type, link.Url, null)))
                .FirstOrDefault();
        }

        /// <summary>
        /// Converts a transcript to lyrics.
        /// </summary>
        /// <param name="content">The transcript as downloaded.</param>
        /// <param name="type">Its media type, or null.</param>
        /// <param name="url">Where it came from, whose extension helps when the type is missing.</param>
        /// <returns>The lyrics' format and text, or null when nothing could be read.</returns>
        public static (string Format, string Text)? Convert(string? content, string? type, string? url)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return null;
            }

            var kind = KindOf(type, url, content);
            var cues = kind switch
            {
                TranscriptKind.Vtt or TranscriptKind.Srt => ParseCaptions(content),
                TranscriptKind.Json => ParseJson(content),
                _ => null,
            };

            if (cues is { Count: > 0 })
            {
                return (TimedFormat, ToLrc(Merge(cues)));
            }

            var text = kind == TranscriptKind.Html ? PodcastFeedParser.StripHtml(content) : content.Trim();
            if (string.IsNullOrWhiteSpace(text) || kind is TranscriptKind.Vtt or TranscriptKind.Srt or TranscriptKind.Json)
            {
                return null;
            }

            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0);
            return (UntimedFormat, string.Join('\n', lines));
        }

        /// <summary>
        /// Merges caption pieces into lines a person reads.
        /// </summary>
        /// <param name="cues">The pieces, in any order.</param>
        /// <returns>The lines, in order.</returns>
        internal static IReadOnlyList<TranscriptCue> Merge(IEnumerable<TranscriptCue> cues)
        {
            var lines = new List<TranscriptCue>();
            TranscriptCue? current = null;
            foreach (var cue in cues.OrderBy(cue => cue.Start))
            {
                var text = cue.Text.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                var speakerChanged = cue.Speaker is not null && !string.Equals(cue.Speaker, current?.Speaker, StringComparison.Ordinal);
                if (current is null
                    || speakerChanged
                    || (cue.Start - current.Start >= _shortestLine && EndsSentence(current.Text))
                    || cue.Start - current.Start >= _longestLine
                    || current.Text.Length >= MostLineCharacters)
                {
                    if (current is not null)
                    {
                        lines.Add(current);
                    }

                    current = new TranscriptCue(cue.Start, cue.Speaker ?? current?.Speaker, text);
                    continue;
                }

                current = new TranscriptCue(current.Start, current.Speaker, current.Text + " " + text);
            }

            if (current is not null)
            {
                lines.Add(current);
            }

            return lines;
        }

        /// <summary>
        /// Writes lines as LRC, naming the speaker where the speaker changes.
        /// </summary>
        /// <param name="lines">The lines.</param>
        /// <returns>The LRC text.</returns>
        internal static string ToLrc(IReadOnlyList<TranscriptCue> lines)
        {
            var builder = new StringBuilder();
            string? speaker = null;
            foreach (var line in lines)
            {
                var start = line.Start < TimeSpan.Zero ? TimeSpan.Zero : line.Start;
                var minutes = (int)start.TotalMinutes;
                var hundredths = start.Milliseconds / 10;
                builder.Append('[')
                    .Append(minutes.ToString("00", CultureInfo.InvariantCulture))
                    .Append(':')
                    .Append(start.Seconds.ToString("00", CultureInfo.InvariantCulture))
                    .Append('.')
                    .Append(hundredths.ToString("00", CultureInfo.InvariantCulture))
                    .Append(']');

                if (line.Speaker is not null && !string.Equals(line.Speaker, speaker, StringComparison.Ordinal))
                {
                    builder.Append(line.Speaker).Append(": ");
                }

                speaker = line.Speaker ?? speaker;

                // Square brackets inside a line would read as another tag to an LRC parser.
                builder.Append(line.Text.Replace('[', '(').Replace(']', ')')).Append('\n');
            }

            return builder.ToString();
        }

        private static List<TranscriptCue> ParseCaptions(string content)
        {
            var cues = new List<TranscriptCue>();
            var blocks = BlankLinePattern().Split(content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            foreach (var block in blocks)
            {
                var lines = block.Split('\n');
                var timing = Array.FindIndex(lines, line => line.Contains("-->", StringComparison.Ordinal));
                if (timing < 0)
                {
                    continue;
                }

                var start = ParseTimestamp(lines[timing].Split("-->")[0]);
                if (start is null)
                {
                    continue;
                }

                string? speaker = null;
                var text = new StringBuilder();
                foreach (var raw in lines.Skip(timing + 1))
                {
                    var voice = VoicePattern().Match(raw);
                    if (voice.Success)
                    {
                        speaker = voice.Groups["name"].Value.Trim();
                    }

                    var clean = WebUtility.HtmlDecode(TagPattern().Replace(raw, string.Empty)).Trim();
                    if (clean.Length > 0)
                    {
                        text.Append(text.Length > 0 ? " " : string.Empty).Append(clean);
                    }
                }

                if (text.Length > 0)
                {
                    cues.Add(new TranscriptCue(start.Value, string.IsNullOrEmpty(speaker) ? null : speaker, text.ToString()));
                }
            }

            return cues;
        }

        private static List<TranscriptCue>? ParseJson(string content)
        {
            try
            {
                using var document = JsonDocument.Parse(content);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("segments", out var segments)
                    || segments.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                var cues = new List<TranscriptCue>();
                foreach (var segment in segments.EnumerateArray())
                {
                    if (segment.ValueKind != JsonValueKind.Object
                        || !segment.TryGetProperty("startTime", out var startValue)
                        || !segment.TryGetProperty("body", out var body)
                        || body.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    double? seconds = startValue.ValueKind switch
                    {
                        JsonValueKind.Number when startValue.TryGetDouble(out var number) => number,
                        JsonValueKind.String => PodcastFeedParser.ParseDuration(startValue.GetString())?.TotalSeconds,
                        _ => null,
                    };
                    if (seconds is null || seconds < 0)
                    {
                        continue;
                    }

                    var speaker = segment.TryGetProperty("speaker", out var who) && who.ValueKind == JsonValueKind.String
                        ? who.GetString()?.Trim()
                        : null;
                    cues.Add(new TranscriptCue(TimeSpan.FromSeconds(seconds.Value), string.IsNullOrEmpty(speaker) ? null : speaker, body.GetString() ?? string.Empty));
                }

                return cues;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static TimeSpan? ParseTimestamp(string text)
        {
            var clean = text.Trim().Replace(',', '.');
            var parts = clean.Split(':');
            if (parts.Length is not (2 or 3))
            {
                return null;
            }

            var values = new double[parts.Length];
            for (var i = 0; i < parts.Length; i++)
            {
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || values[i] < 0)
                {
                    return null;
                }
            }

            var seconds = parts.Length == 3
                ? (values[0] * 3600) + (values[1] * 60) + values[2]
                : (values[0] * 60) + values[1];
            return TimeSpan.FromSeconds(seconds);
        }

        private static bool EndsSentence(string text)
        {
            var trimmed = text.TrimEnd('"', '\'', ')', '”', '’');
            return trimmed.Length > 0 && trimmed[^1] is '.' or '?' or '!' or '…';
        }

        private static bool LanguageMatches(string? offered, string? wanted)
        {
            if (string.IsNullOrWhiteSpace(offered) || string.IsNullOrWhiteSpace(wanted))
            {
                return string.IsNullOrWhiteSpace(offered);
            }

            return offered.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
                || wanted.StartsWith(offered, StringComparison.OrdinalIgnoreCase);
        }

        private static int Rank(TranscriptKind kind)
        {
            return kind switch
            {
                TranscriptKind.Vtt => 0,
                TranscriptKind.Srt => 1,
                TranscriptKind.Json => 2,
                TranscriptKind.Html => 3,
                TranscriptKind.Text => 4,
                _ => 5,
            };
        }

        private static TranscriptKind KindOf(string? type, string? url, string? content)
        {
            var mediaType = (type ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
            var index = Array.IndexOf(_preferredTypes, mediaType);
            if (index >= 0)
            {
                return index switch
                {
                    0 => TranscriptKind.Vtt,
                    1 or 2 or 3 => TranscriptKind.Srt,
                    4 => TranscriptKind.Json,
                    5 => TranscriptKind.Html,
                    _ => TranscriptKind.Text,
                };
            }

            var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url ?? string.Empty;
            var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
            switch (extension)
            {
                case ".vtt":
                    return TranscriptKind.Vtt;
                case ".srt":
                    return TranscriptKind.Srt;
                case ".json":
                    return TranscriptKind.Json;
                case ".html" or ".htm":
                    return TranscriptKind.Html;
                case ".txt":
                    return TranscriptKind.Text;
            }

            var head = (content ?? string.Empty).TrimStart();
            if (head.StartsWith("WEBVTT", StringComparison.Ordinal))
            {
                return TranscriptKind.Vtt;
            }

            if (head.StartsWith('{', StringComparison.Ordinal))
            {
                return TranscriptKind.Json;
            }

            if (head.Contains("-->", StringComparison.Ordinal))
            {
                return TranscriptKind.Srt;
            }

            return head.StartsWith('<', StringComparison.Ordinal) ? TranscriptKind.Html : TranscriptKind.Text;
        }

        [GeneratedRegex(@"\n[ \t]*\n+", RegexOptions.CultureInvariant)]
        private static partial Regex BlankLinePattern();

        [GeneratedRegex(@"<v(?:\.[^ >]*)?\s+(?<name>[^>]+)>", RegexOptions.CultureInvariant)]
        private static partial Regex VoicePattern();

        [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
        private static partial Regex TagPattern();

        /// <summary>
        /// One piece of timed transcript: where it starts, who speaks, what is said.
        /// </summary>
        internal sealed class TranscriptCue
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="TranscriptCue"/> class.
            /// </summary>
            /// <param name="start">Where the piece starts.</param>
            /// <param name="speaker">Who speaks, or null when the transcript does not say.</param>
            /// <param name="text">What is said.</param>
            public TranscriptCue(TimeSpan start, string? speaker, string text)
            {
                Start = start;
                Speaker = speaker;
                Text = text;
            }

            /// <summary>
            /// Gets where the piece starts.
            /// </summary>
            public TimeSpan Start { get; }

            /// <summary>
            /// Gets who speaks, or null.
            /// </summary>
            public string? Speaker { get; }

            /// <summary>
            /// Gets what is said.
            /// </summary>
            public string Text { get; }
        }
    }
}

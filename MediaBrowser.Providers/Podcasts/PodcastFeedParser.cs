#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Reads a podcast's RSS feed into a <see cref="PodcastFeed"/>.
    /// </summary>
    /// <remarks>
    /// Kept apart from the HTTP so it can be tested on a string. Feeds are
    /// untidy in the same few ways -- markup inside descriptions, dates with
    /// American zone names .NET does not know, durations as either a clock
    /// reading or a count of seconds, categories nested two deep -- and each
    /// of those has a case below.
    /// </remarks>
    public static partial class PodcastFeedParser
    {
        private static readonly XNamespace _itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
        private static readonly XNamespace _content = "http://purl.org/rss/1.0/modules/content/";

        /// <summary>
        /// The Podcasting 2.0 namespace, under both of the addresses feeds declare it by:
        /// the one the specification names, and the older address of the specification's
        /// own document, which its authors' feeds and many hosts still use.
        /// </summary>
        private static readonly XNamespace[] _podcast =
        {
            "https://podcastindex.org/namespace/1.0",
            "https://github.com/Podcastindex-org/podcast-namespace/blob/main/docs/1.0.md",
        };

        private static readonly XNamespace _podlove = "http://podlove.org/simple-chapters";

        /// <summary>
        /// The longest an episode, or a chapter's start, can plausibly be.
        /// </summary>
        private static readonly TimeSpan _longestPlausible = TimeSpan.FromDays(10);

        /// <summary>
        /// Reads a feed from a stream.
        /// </summary>
        /// <param name="stream">The feed's XML.</param>
        /// <returns>The feed.</returns>
        /// <exception cref="FormatException">The document is not an RSS feed.</exception>
        /// <exception cref="XmlException">The document is not well-formed XML.</exception>
        public static PodcastFeed Parse(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);

            using var reader = XmlReader.Create(stream, ReaderSettings());
            return Parse(XDocument.Load(reader, LoadOptions.None));
        }

        /// <summary>
        /// Reads a feed from a string.
        /// </summary>
        /// <param name="xml">The feed's XML.</param>
        /// <returns>The feed.</returns>
        /// <exception cref="FormatException">The document is not an RSS feed.</exception>
        /// <exception cref="XmlException">The document is not well-formed XML.</exception>
        public static PodcastFeed Parse(string xml)
        {
            ArgumentNullException.ThrowIfNull(xml);

            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, ReaderSettings());
            return Parse(XDocument.Load(reader, LoadOptions.None));
        }

        /// <summary>
        /// Reads a feed from a parsed document.
        /// </summary>
        /// <param name="document">The feed's XML.</param>
        /// <returns>The feed.</returns>
        /// <exception cref="FormatException">The document is not an RSS feed.</exception>
        public static PodcastFeed Parse(XDocument document)
        {
            ArgumentNullException.ThrowIfNull(document);

            var channel = document.Root?.Element("channel");
            if (channel is null)
            {
                throw new FormatException("Not an RSS feed: there is no <channel> element.");
            }

            var itunesImage = channel.Element(_itunes + "image")?.Attribute("href")?.Value;
            var rssImage = channel.Element("image")?.Element("url")?.Value;

            return new PodcastFeed
            {
                Title = Text(channel.Element("title")),
                Description = PodcastShowNotes.ToMarkdown(FirstText(
                    channel.Element("description"),
                    channel.Element(_itunes + "summary"),
                    channel.Element(_itunes + "subtitle"))),
                Author = Author(channel),
                ImageUrl = Clean(itunesImage) ?? Clean(rssImage),
                Link = Text(channel.Element("link")),
                Language = Text(channel.Element("language")),
                IsSerial = string.Equals(Text(channel.Element(_itunes + "type")), "serial", StringComparison.OrdinalIgnoreCase),
                Categories = Categories(channel),
                Episodes = channel.Elements("item").Select(ParseEpisode).ToList()
            };
        }

        /// <summary>
        /// Reads a date the way feeds write them: RFC 822, with or without a zone name.
        /// </summary>
        /// <param name="text">The date text.</param>
        /// <returns>The moment in UTC, or null when it cannot be read.</returns>
        public static DateTime? ParseDate(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            text = text.Trim();
            const DateTimeStyles Styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, Styles, out var when))
            {
                return when.UtcDateTime;
            }

            // Two things feeds get wrong that .NET refuses outright. A day
            // name that does not match the date ("Fri, 30 Mar 2016" was a
            // Wednesday) fails the whole parse, and the day name carries no
            // information the date does not, so it goes. And "PST" or "EST"
            // after the time: .NET reads GMT and UT and not the American zone
            // names, and a feed that uses one uses it on every episode. Read
            // as UTC; a few hours either way does not change which day an
            // episode belongs to for the purpose here.
            var loosened = LeadingDayNamePattern().Replace(text, string.Empty);
            if (DateTimeOffset.TryParse(loosened, CultureInfo.InvariantCulture, Styles, out when))
            {
                return when.UtcDateTime;
            }

            loosened = TrailingZoneNamePattern().Replace(loosened, string.Empty);
            if (DateTimeOffset.TryParse(loosened, CultureInfo.InvariantCulture, Styles, out when))
            {
                return when.UtcDateTime;
            }

            return null;
        }

        /// <summary>
        /// Reads an iTunes duration: a clock reading such as 1:02:03 or 62:03, or a count of seconds.
        /// </summary>
        /// <param name="text">The duration text.</param>
        /// <returns>The duration, or null when it cannot be read.</returns>
        public static TimeSpan? ParseDuration(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            text = text.Trim();
            if (text.Contains(':', StringComparison.Ordinal))
            {
                var parts = text.Split(':');
                if (parts.Length is not (2 or 3))
                {
                    return null;
                }

                var values = new double[parts.Length];
                for (var i = 0; i < parts.Length; i++)
                {
                    if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                    {
                        return null;
                    }
                }

                var seconds = values.Length == 3
                    ? (values[0] * 3600) + (values[1] * 60) + values[2]
                    : (values[0] * 60) + values[1];
                return PlausibleSeconds(seconds) ? TimeSpan.FromSeconds(seconds) : null;
            }

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var total) && PlausibleSeconds(total)
                ? TimeSpan.FromSeconds(total)
                : null;
        }

        /// <summary>
        /// Whether a number of seconds could be a point in, or the length of, an episode.
        /// </summary>
        /// <param name="seconds">The number as the feed wrote it.</param>
        /// <returns>True for a finite, non-negative count of no more than ten days.</returns>
        /// <remarks>
        /// "1e309" parses as infinity, and a time span made of infinity, or of any
        /// count past about ten thousand days, throws; one such entry used to take
        /// the whole feed down with it, every episode unmatched.
        /// </remarks>
        internal static bool PlausibleSeconds(double seconds)
        {
            return double.IsFinite(seconds) && seconds >= 0 && seconds <= _longestPlausible.TotalSeconds;
        }

        /// <summary>
        /// Reduces a description to text: tags dropped, entities decoded, paragraph breaks kept as blank lines.
        /// </summary>
        /// <param name="html">The description as the feed carries it.</param>
        /// <returns>Plain text, or null when nothing is left.</returns>
        public static string StripHtml(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            var text = ParagraphEndPattern().Replace(html, "\n\n");
            text = LineBreakTagPattern().Replace(text, "\n");
            text = TagPattern().Replace(text, string.Empty);
            text = WebUtility.HtmlDecode(text);
            text = SpacesPattern().Replace(text, " ");
            text = string.Join('\n', text.Split('\n').Select(line => line.Trim())).Trim();
            text = BlankLinesPattern().Replace(text, "\n\n");
            return text.Length == 0 ? null : text;
        }

        private static XmlReaderSettings ReaderSettings()
        {
            return new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            };
        }

        private static PodcastFeedEpisode ParseEpisode(XElement item)
        {
            return new PodcastFeedEpisode
            {
                Title = Text(item.Element("title")),
                Guid = Text(item.Element("guid")),
                EnclosureUrl = Clean(item.Element("enclosure")?.Attribute("url")?.Value),
                EnclosureLength = Length(item.Element("enclosure")?.Attribute("length")?.Value),
                // The full show notes first: content:encoded is where hosts put the
                // HTML with the links, and description is often a summary of it.
                Description = PodcastShowNotes.ToMarkdown(FirstText(
                    item.Element(_content + "encoded"),
                    item.Element("description"),
                    item.Element(_itunes + "summary"),
                    item.Element(_itunes + "subtitle"))),
                PublishedAt = ParseDate(Text(item.Element("pubDate"))),
                Duration = ParseDuration(Text(item.Element(_itunes + "duration"))),
                EpisodeNumber = Number(item.Element(_itunes + "episode")),
                SeasonNumber = Number(item.Element(_itunes + "season")),
                EpisodeType = Text(item.Element(_itunes + "episodeType"))?.ToLowerInvariant(),
                Transcripts = PodcastElements(item, "transcript")
                    .Select(link => (Url: Clean(link.Attribute("url")?.Value), Link: link))
                    .Where(found => found.Url is not null)
                    .Select(found => new PodcastTranscriptLink(
                        found.Url,
                        Clean(found.Link.Attribute("type")?.Value),
                        Clean(found.Link.Attribute("language")?.Value),
                        Clean(found.Link.Attribute("rel")?.Value)))
                    .ToList(),
                ChaptersUrl = Clean(PodcastElements(item, "chapters").FirstOrDefault()?.Attribute("url")?.Value),
                InlineChapters = ReadInlineChapters(item)
            };
        }

        private static IEnumerable<XElement> PodcastElements(XElement item, string name)
        {
            return _podcast.SelectMany(ns => item.Elements(ns + name));
        }

        private static IReadOnlyList<PodcastChapter> ReadInlineChapters(XElement item)
        {
            var chapters = item.Element(_podlove + "chapters")?.Elements(_podlove + "chapter");
            if (chapters is null)
            {
                return Array.Empty<PodcastChapter>();
            }

            var found = new List<PodcastChapter>();
            foreach (var chapter in chapters)
            {
                var start = ParseDuration(Clean(chapter.Attribute("start")?.Value));
                if (start.HasValue)
                {
                    found.Add(new PodcastChapter(start.Value, Clean(chapter.Attribute("title")?.Value) ?? string.Empty));
                }
            }

            return PodcastChapters.Normalise(found);
        }

        private static string Author(XElement channel)
        {
            var author = FirstText(
                channel.Element(_itunes + "author"),
                channel.Element(_itunes + "owner")?.Element(_itunes + "name"));
            if (author is not null)
            {
                return author;
            }

            // managingEditor is an address with the name in brackets after it,
            // and the name is the only part anybody wants to read.
            var editor = Text(channel.Element("managingEditor"));
            if (editor is null)
            {
                return null;
            }

            var match = EditorNamePattern().Match(editor);
            return match.Success ? Clean(match.Groups["name"].Value) : editor;
        }

        private static IReadOnlyList<string> Categories(XElement channel)
        {
            var found = new List<string>();
            foreach (var category in channel.Elements(_itunes + "category"))
            {
                AddCategory(found, category.Attribute("text")?.Value);
                foreach (var child in category.Elements(_itunes + "category"))
                {
                    AddCategory(found, child.Attribute("text")?.Value);
                }
            }

            foreach (var category in channel.Elements("category"))
            {
                AddCategory(found, category.Value);
            }

            return found;
        }

        private static void AddCategory(List<string> found, string text)
        {
            text = Clean(WebUtility.HtmlDecode(text ?? string.Empty));
            if (text is not null && !found.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                found.Add(text);
            }
        }

        private static int? Number(XElement element)
        {
            var text = Text(element);
            return text is not null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        }

        /// <summary>
        /// A byte count from an enclosure's length: hosts write 0 or 1 for "unknown", which is no size.
        /// </summary>
        private static long? Length(string text)
        {
            return long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes > 1
                ? bytes
                : null;
        }

        private static string FirstText(params XElement[] elements)
        {
            foreach (var element in elements)
            {
                var text = Text(element);
                if (text is not null)
                {
                    return text;
                }
            }

            return null;
        }

        private static string Text(XElement element)
        {
            return Clean(element?.Value);
        }

        private static string Clean(string text)
        {
            if (text is null)
            {
                return null;
            }

            text = text.Trim();
            return text.Length == 0 ? null : text;
        }

        [GeneratedRegex(@"<\s*/(?:p|div|li|h[1-6])\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ParagraphEndPattern();

        [GeneratedRegex(@"<\s*br\s*/?\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex LineBreakTagPattern();

        [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
        private static partial Regex TagPattern();

        [GeneratedRegex(@"[ \t ]+", RegexOptions.CultureInvariant)]
        private static partial Regex SpacesPattern();

        [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant)]
        private static partial Regex BlankLinesPattern();

        [GeneratedRegex(@"\s+[A-Za-z]{1,5}$", RegexOptions.CultureInvariant)]
        private static partial Regex TrailingZoneNamePattern();

        [GeneratedRegex(@"^[A-Za-z]{3,9},\s*", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingDayNamePattern();

        [GeneratedRegex(@"^\S+@\S+\s*\((?<name>[^()]+)\)\s*$", RegexOptions.CultureInvariant)]
        private static partial Regex EditorNamePattern();
    }
}

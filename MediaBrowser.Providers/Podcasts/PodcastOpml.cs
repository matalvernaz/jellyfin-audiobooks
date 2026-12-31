using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Reads the feeds out of an OPML file, the list a podcast app exports of the shows somebody follows.
    /// </summary>
    public static class PodcastOpml
    {
        /// <summary>
        /// The most characters a file may run to. Far above any real list of shows.
        /// </summary>
        public const int MostCharacters = 2 * 1024 * 1024;

        /// <summary>
        /// The sentence for a file with no feeds in it.
        /// </summary>
        public const string NoFeeds = "That is not an OPML file with any podcast feeds in it.";

        /// <summary>
        /// The sentence for a file too large to be a list of shows.
        /// </summary>
        public const string TooLarge = "The file is too large to be an OPML file.";

        /// <summary>
        /// Reads every feed the file lists, once each.
        /// </summary>
        /// <param name="text">The file's text.</param>
        /// <returns>The feeds in the file's order, each address in its canonical spelling, a feed listed twice given once.</returns>
        /// <exception cref="ArgumentException">The text is too large, cannot be read as XML, is not OPML, or lists no feed.</exception>
        /// <remarks>
        /// Every outline carrying an xmlUrl counts, at any depth: exporters nest
        /// shows under folders and disagree about the type attribute. No DTD is
        /// read and nothing outside the text is resolved.
        /// </remarks>
        public static IReadOnlyList<PodcastOpmlFeed> Parse(string? text)
        {
            text ??= string.Empty;
            if (text.Length > MostCharacters)
            {
                throw new ArgumentException(TooLarge);
            }

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };

            var feeds = new List<PodcastOpmlFeed>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sawRoot = false;
            try
            {
                using var reader = XmlReader.Create(new StringReader(text), settings);
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element)
                    {
                        continue;
                    }

                    if (!sawRoot)
                    {
                        sawRoot = true;
                        if (!string.Equals(reader.LocalName, "opml", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new ArgumentException(NoFeeds);
                        }

                        continue;
                    }

                    if (!string.Equals(reader.LocalName, "outline", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var url = PodcastFeedUrls.Canonical(Attribute(reader, "xmlUrl"));
                    if (url.Length == 0 || !seen.Add(url))
                    {
                        continue;
                    }

                    // The title attribute is the feed's own title (OPML 2.0). The text is what
                    // the app showed, which some apps fill with the show's description, so it
                    // names the show only where there is no title.
                    var title = Attribute(reader, "title");
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = Attribute(reader, "text");
                    }

                    feeds.Add(new PodcastOpmlFeed { Title = (title ?? string.Empty).Trim(), Url = url });
                }
            }
            catch (XmlException ex)
            {
                // No parameter name: it would be tacked onto the sentence the client shows.
                throw new ArgumentException(
                    "The file could not be read at line " + ex.LineNumber.ToString(CultureInfo.InvariantCulture) + ".",
                    ex);
            }

            if (feeds.Count == 0)
            {
                throw new ArgumentException(NoFeeds);
            }

            return feeds;
        }

        private static string? Attribute(XmlReader reader, string name)
        {
            if (!reader.HasAttributes)
            {
                return null;
            }

            string? found = null;
            for (var i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                if (string.Equals(reader.LocalName, name, StringComparison.OrdinalIgnoreCase))
                {
                    found = reader.Value;
                    break;
                }
            }

            reader.MoveToElement();
            return found;
        }
    }
}

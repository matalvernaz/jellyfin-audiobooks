using System;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Turns a feed's show notes into Markdown that keeps their links.
    /// </summary>
    /// <remarks>
    /// Show notes are HTML, and the links in them (the guest's site, the book
    /// discussed, the sponsor code) are most of their use. Plain text threw the
    /// links away. Markdown keeps them in a form both clients here read: the
    /// Jellyfin web client renders an overview as Markdown, and EchoFin reads it
    /// with its links tappable, so a screen reader announces "link" instead of
    /// spelling out an address. Paragraphs become blank lines, line breaks hard
    /// breaks, list items "- " lines, and a bare address in the text a link of
    /// its own. Everything else a tag could do is dropped, and every character
    /// Markdown would read as syntax is escaped, so a description never turns
    /// itself into a heading or a list by accident.
    /// </remarks>
    public static partial class PodcastShowNotes
    {
        /// <summary>
        /// Stands for a paragraph break while the text is being assembled.
        /// </summary>
        private const char ParagraphMark = '\uE002';

        /// <summary>
        /// Stands for a line break while the text is being assembled.
        /// </summary>
        private const char LineMark = '\uE001';

        /// <summary>
        /// Converts show notes, HTML or plain text, to Markdown.
        /// </summary>
        /// <param name="notes">The notes as the feed carries them.</param>
        /// <returns>Markdown, or null when nothing is left.</returns>
        public static string? ToMarkdown(string? notes)
        {
            if (string.IsNullOrWhiteSpace(notes))
            {
                return null;
            }

            var source = CommentPattern().Replace(ScriptOrStylePattern().Replace(notes, string.Empty), string.Empty);
            var writer = new Writer(isPlainText: !TagPattern().IsMatch(source));
            var position = 0;
            foreach (Match tag in TagPattern().Matches(source))
            {
                writer.Text(source[position..tag.Index]);
                writer.Tag(tag.Value);
                position = tag.Index + tag.Length;
            }

            writer.Text(source[position..]);
            return writer.Finish();
        }

        /// <summary>
        /// Escapes the characters Markdown would read as syntax.
        /// </summary>
        /// <param name="text">Plain text.</param>
        /// <param name="atLineStart">Whether the text begins a line, where a leading "#", "-", "+" or "1." would start a heading or a list.</param>
        /// <returns>The text, safe to place in Markdown.</returns>
        internal static string Escape(string text, bool atLineStart)
        {
            var builder = new StringBuilder(text.Length + 8);
            foreach (var character in text)
            {
                if (character is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>')
                {
                    builder.Append('\\');
                }

                builder.Append(character);
            }

            var escaped = builder.ToString();
            if (!atLineStart)
            {
                return escaped;
            }

            var leading = escaped.Length - escaped.TrimStart().Length;
            var rest = escaped[leading..];
            if (rest.Length > 0 && rest[0] is '#' or '-' or '+' or '=')
            {
                return escaped[..leading] + "\\" + rest;
            }

            var ordinal = OrderedListPattern().Match(rest);
            if (ordinal.Success)
            {
                var marker = ordinal.Groups["digits"].Length;
                return escaped[..leading] + rest[..marker] + "\\" + rest[marker..];
            }

            return escaped;
        }

        [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
        private static partial Regex ScriptOrStylePattern();

        [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
        private static partial Regex CommentPattern();

        [GeneratedRegex(@"<\s*(/?)\s*([a-zA-Z][a-zA-Z0-9]*)\b[^>]*>", RegexOptions.CultureInvariant)]
        private static partial Regex TagPattern();

        [GeneratedRegex(@"\bhref\s*=\s*(?:""(?<url>[^""]*)""|'(?<url>[^']*)'|(?<url>[^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex HrefPattern();

        [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex BareUrlPattern();

        [GeneratedRegex(@"^(?<digits>\d+)[.)]", RegexOptions.CultureInvariant)]
        private static partial Regex OrderedListPattern();

        [GeneratedRegex(@"[ \t\r\n\f ]+", RegexOptions.CultureInvariant)]
        private static partial Regex WhitespacePattern();

        private sealed class Writer
        {
            private readonly bool _isPlainText;
            private readonly StringBuilder _output = new();
            private StringBuilder? _linkText;
            private string? _linkHref;

            /// <summary>
            /// Whether the next text begins a line, where a leading "#", "-", "+" or "1." would be read as structure.
            /// </summary>
            private bool _lineStart = true;

            public Writer(bool isPlainText)
            {
                _isPlainText = isPlainText;
            }

            public void Text(string raw)
            {
                if (raw.Length == 0)
                {
                    return;
                }

                var decoded = WebUtility.HtmlDecode(raw);
                if (!_isPlainText)
                {
                    Run(WhitespacePattern().Replace(decoded, " "));
                    return;
                }

                var normalised = decoded.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                var paragraphs = normalised.Split("\n\n", StringSplitOptions.None);
                for (var p = 0; p < paragraphs.Length; p++)
                {
                    if (p > 0)
                    {
                        Break(ParagraphMark);
                    }

                    var lines = paragraphs[p].Split('\n');
                    for (var l = 0; l < lines.Length; l++)
                    {
                        if (l > 0)
                        {
                            Break(LineMark);
                        }

                        Run(WhitespacePattern().Replace(lines[l], " "));
                    }
                }
            }

            public void Tag(string tag)
            {
                var match = TagPattern().Match(tag);
                var closing = match.Groups[1].Length > 0;
                var name = match.Groups[2].Value.ToLowerInvariant();
                switch (name)
                {
                    case "a" when !closing:
                        OpenLink(tag);
                        break;
                    case "a":
                        CloseLink();
                        break;
                    case "br":
                        if (_linkText is null)
                        {
                            Break(LineMark);
                        }
                        else
                        {
                            _linkText.Append(' ');
                        }

                        break;
                    case "li" when !closing:
                        CloseLink();
                        Break(LineMark);
                        _output.Append("- ");
                        break;
                    case "p" or "div" or "ul" or "ol" or "blockquote" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "table" or "tr" or "section" or "article" or "hr":
                        CloseLink();
                        Break(ParagraphMark);
                        break;
                }
            }

            public string? Finish()
            {
                CloseLink();
                var text = _output.ToString();
                var builder = new StringBuilder(text.Length);
                var pendingBreak = '\0';
                foreach (var character in text)
                {
                    if (character is ParagraphMark or LineMark)
                    {
                        pendingBreak = pendingBreak == ParagraphMark || character == ParagraphMark ? ParagraphMark : LineMark;
                        continue;
                    }

                    if (pendingBreak != '\0')
                    {
                        if (character == ' ')
                        {
                            continue;
                        }

                        TrimTrailingSpaces(builder);
                        if (builder.Length > 0)
                        {
                            builder.Append(pendingBreak == ParagraphMark ? "\n\n" : "  \n");
                        }

                        pendingBreak = '\0';
                    }

                    if (character == ' ' && (builder.Length == 0 || builder[^1] is ' ' or '\n'))
                    {
                        continue;
                    }

                    builder.Append(character);
                }

                TrimTrailingSpaces(builder);
                var result = builder.ToString().Trim();
                return result.Length == 0 ? null : result;
            }

            private static void TrimTrailingSpaces(StringBuilder builder)
            {
                while (builder.Length > 0 && builder[^1] == ' ')
                {
                    builder.Length--;
                }
            }

            private void Break(char mark)
            {
                _output.Append(mark);
                _lineStart = true;
            }

            private void Run(string text)
            {
                var position = 0;
                foreach (Match url in BareUrlPattern().Matches(text))
                {
                    var address = url.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '\'', '"');
                    Plain(text[position..url.Index]);
                    if (_linkText is null)
                    {
                        _output.Append('<').Append(address).Append('>');
                        _lineStart = false;
                    }
                    else
                    {
                        Plain(address);
                    }

                    position = url.Index + address.Length;
                }

                Plain(text[position..]);
            }

            private void Plain(string text)
            {
                if (text.Length == 0)
                {
                    return;
                }

                if (_linkText is not null)
                {
                    _linkText.Append(Escape(text, false));
                    return;
                }

                var hasWords = text.Trim().Length > 0;
                _output.Append(Escape(text, _lineStart && hasWords));
                if (hasWords)
                {
                    _lineStart = false;
                }
            }

            private void OpenLink(string tag)
            {
                CloseLink();
                var href = WebUtility.HtmlDecode(HrefPattern().Match(tag).Groups["url"].Value).Trim();
                if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                {
                    _linkHref = href.Replace(">", "%3E", StringComparison.Ordinal).Replace(" ", "%20", StringComparison.Ordinal);
                    _linkText = new StringBuilder();
                }
            }

            private void CloseLink()
            {
                if (_linkText is null || _linkHref is null)
                {
                    _linkText = null;
                    _linkHref = null;
                    return;
                }

                var text = WhitespacePattern().Replace(_linkText.ToString(), " ").Trim();
                var href = _linkHref;
                _linkText = null;
                _linkHref = null;
                _lineStart = false;

                var bare = text.Replace("\\", string.Empty, StringComparison.Ordinal);
                if (text.Length == 0 || string.Equals(bare.TrimEnd('/'), href.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                {
                    _output.Append('<').Append(href).Append('>');
                    return;
                }

                _output.Append('[').Append(text).Append("](<").Append(href).Append(">)");
            }
        }
    }
}

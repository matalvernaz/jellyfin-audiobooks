using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Names a fetched episode's file the way the files already in its folder are named.
    /// </summary>
    /// <remarks>
    /// A folder somebody filled by hand has a naming scheme, and every pointer to it
    /// (a phone's file browser, a playlist, a habit) assumes the scheme holds. So a
    /// new file follows the folder rather than the fetcher: dashes for words where
    /// the folder joins words with dashes, a date first where the folder starts with
    /// dates, and otherwise the title as it is, with the characters a file name cannot
    /// hold swapped for their full-width look-alikes, which is what the folders here
    /// already contain. A folder with nothing in it yet gets dates first, so it lists
    /// in order everywhere.
    /// </remarks>
    public static partial class PodcastFileNames
    {
        /// <summary>
        /// The share of a folder's files that must start with a date for the folder to count as dated.
        /// </summary>
        private const double DatedShare = 0.5;

        /// <summary>
        /// The share of a folder's files that must join words with dashes for the folder to count as hyphenated.
        /// </summary>
        private const double HyphenatedShare = 0.8;

        /// <summary>
        /// Fewer files than this are not a scheme, and a new file gets the default.
        /// </summary>
        private const int FewestFilesToJudge = 3;

        /// <summary>
        /// The share of a folder's files that must carry an underscore for the folder to count as underscored, when no file says more.
        /// </summary>
        private const double UnderscoredShare = 0.3;

        /// <summary>
        /// The punctuation the underscored scheme keeps; every other symbol becomes an underscore.
        /// </summary>
        private const string UnderscoreKeeps = "'.,()-&";

        /// <summary>
        /// The most bytes a file's stem may take, leaving room for the extension under the 255-byte limit most file systems share.
        /// </summary>
        private const int MostStemBytes = 200;

        /// <summary>
        /// What a file is called when its entry has no title at all.
        /// </summary>
        private const string UntitledStem = "Episode";

        /// <summary>
        /// The extension assumed when neither the address nor the content type says.
        /// </summary>
        private const string DefaultExtension = ".mp3";

        private static readonly Dictionary<string, string> _extensionByContentType = new(StringComparer.OrdinalIgnoreCase)
        {
            ["audio/mpeg"] = ".mp3",
            ["audio/mp3"] = ".mp3",
            ["audio/mp4"] = ".m4a",
            ["audio/x-m4a"] = ".m4a",
            ["audio/m4a"] = ".m4a",
            ["audio/aac"] = ".aac",
            ["audio/ogg"] = ".ogg",
            ["audio/opus"] = ".opus",
            ["audio/flac"] = ".flac",
            ["audio/x-flac"] = ".flac",
            ["audio/wav"] = ".wav",
            ["audio/x-wav"] = ".wav",
            ["video/mp4"] = ".mp4",
        };

        private static readonly Dictionary<char, char> _fullWidth = new()
        {
            ['/'] = '⧸',
            ['\\'] = '⧹',
            [':'] = '：',
            ['*'] = '＊',
            ['?'] = '？',
            ['"'] = '＂',
            ['<'] = '＜',
            ['>'] = '＞',
            ['|'] = '｜',
        };

        /// <summary>
        /// The naming scheme a folder's files follow.
        /// </summary>
        /// <param name="stems">The names, without extensions, of the files already in the folder.</param>
        /// <returns>The scheme; <see cref="PodcastFileNameStyle.Dated"/> when there are too few files to have one.</returns>
        public static PodcastFileNameStyle Detect(IReadOnlyCollection<string> stems)
        {
            ArgumentNullException.ThrowIfNull(stems);

            if (stems.Count < FewestFilesToJudge)
            {
                return PodcastFileNameStyle.Dated;
            }

            var dated = stems.Count(stem => DatePrefixPattern().IsMatch(stem));
            if (dated >= stems.Count * DatedShare)
            {
                return PodcastFileNameStyle.Dated;
            }

            var hyphenated = stems.Count(stem => !stem.Contains(' ', StringComparison.Ordinal) && stem.Contains('-', StringComparison.Ordinal));
            if (hyphenated >= stems.Count * HyphenatedShare)
            {
                return PodcastFileNameStyle.Hyphenated;
            }

            var underscored = stems.Count(stem => stem.Contains('_', StringComparison.Ordinal));
            if (underscored >= stems.Count * UnderscoredShare)
            {
                return PodcastFileNameStyle.Underscored;
            }

            return PodcastFileNameStyle.Plain;
        }

        /// <summary>
        /// The naming scheme a folder's files follow, learned from the files already matched to their feed entries.
        /// </summary>
        /// <param name="stems">The names, without extensions, of every file already in the folder.</param>
        /// <param name="matched">For each file matched to a feed entry, that entry's title and the file's name without its extension.</param>
        /// <returns>The scheme that turns the most of those titles into exactly the names the folder already has; what the names alone suggest when none does.</returns>
        /// <remarks>
        /// The surest evidence of how a folder names its files is what it did with
        /// titles it already had: "Chapter 42: Speedrun!" filed as "Chapter 42_
        /// Speedrun" is an underscored folder, "Announcement: 2023" filed as
        /// "Announcement： 2023" a plain one. Titles with nothing to tell the schemes
        /// apart count for every one of them, so a tie goes to the plain name, which
        /// is what such a folder already looks like. A dated folder stays dated.
        /// </remarks>
        public static PodcastFileNameStyle Detect(IReadOnlyCollection<string> stems, IReadOnlyCollection<(string Title, string Stem)> matched)
        {
            ArgumentNullException.ThrowIfNull(stems);
            ArgumentNullException.ThrowIfNull(matched);

            var fromStems = Detect(stems);
            if (fromStems == PodcastFileNameStyle.Dated || matched.Count == 0)
            {
                return fromStems;
            }

            var plain = matched.Count(pair => string.Equals(Plain(pair.Title), pair.Stem, StringComparison.Ordinal));
            var underscored = matched.Count(pair => string.Equals(Underscore(pair.Title), pair.Stem, StringComparison.Ordinal));
            var hyphenated = matched.Count(pair => string.Equals(Hyphenate(pair.Title), pair.Stem, StringComparison.Ordinal));
            var best = Math.Max(plain, Math.Max(underscored, hyphenated));
            if (best == 0)
            {
                return fromStems;
            }

            if (plain == best)
            {
                return PodcastFileNameStyle.Plain;
            }

            return underscored == best ? PodcastFileNameStyle.Underscored : PodcastFileNameStyle.Hyphenated;
        }

        /// <summary>
        /// The file name an entry gets in a folder of the given scheme.
        /// </summary>
        /// <param name="style">The folder's scheme.</param>
        /// <param name="title">The entry's title.</param>
        /// <param name="published">When the entry came out, or null.</param>
        /// <param name="extension">The extension, with or without its dot.</param>
        /// <returns>The file name, extension included.</returns>
        public static string Name(PodcastFileNameStyle style, string? title, DateTime? published, string? extension)
        {
            var stem = style switch
            {
                PodcastFileNameStyle.Hyphenated => Hyphenate(title),
                PodcastFileNameStyle.Underscored => Underscore(title),
                PodcastFileNameStyle.Dated when published.HasValue =>
                    published.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " - " + Plain(title),
                _ => Plain(title),
            };

            if (stem.Length == 0 || string.Equals(stem, "-", StringComparison.Ordinal))
            {
                stem = published?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? UntitledStem;
            }

            return Shorten(stem) + NormaliseExtension(extension);
        }

        /// <summary>
        /// A file name made from a name a route wrote, shortened as every other is.
        /// </summary>
        /// <param name="stem">The name without its extension, already safe for a file name (see <see cref="Tidy"/>).</param>
        /// <param name="extension">The extension, with or without its dot.</param>
        /// <returns>The file name.</returns>
        public static string Exact(string stem, string? extension)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stem);
            return Shorten(stem) + NormaliseExtension(extension);
        }

        /// <summary>
        /// A title as somebody naming a file by hand writes it: a colon becomes a dash, a slash a hyphen, double quotes single, and what else a file name cannot hold is left out.
        /// </summary>
        /// <param name="title">The title, or null.</param>
        /// <returns>The stem; empty for no title.</returns>
        /// <remarks>
        /// For a folder somebody named themselves, where neither the full-width
        /// look-alikes of <see cref="Plain"/> nor the underscores of
        /// <see cref="Underscore"/> appear: "Mider-Span: Can You Slay?" is filed as
        /// "Mider-Span - Can You Slay".
        /// </remarks>
        public static string Tidy(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(title.Length);
            foreach (var character in title)
            {
                switch (character)
                {
                    case ':':
                        builder.Append(" -");
                        break;
                    case '/':
                    case '\\':
                        builder.Append('-');
                        break;
                    case '"':
                        builder.Append('\'');
                        break;
                    case '?':
                    case '*':
                    case '<':
                    case '>':
                    case '|':
                        break;
                    default:
                        if (!char.IsControl(character))
                        {
                            builder.Append(character);
                        }

                        break;
                }
            }

            var tidy = WhitespacePattern().Replace(builder.ToString(), " ").Trim();
            return Shorten(tidy.TrimStart('.').TrimEnd('.', ' '));
        }

        /// <summary>
        /// A file name no file in the folder has yet, for an entry whose own name another entry's file already took.
        /// </summary>
        /// <param name="fileName">The name the entry would get, extension included.</param>
        /// <param name="takenStems">The names, without extension, of the files the folder holds that are other entries.</param>
        /// <param name="published">When the entry came out, or null.</param>
        /// <returns>The name itself when it is free; otherwise the name with the entry's date, or a number, in brackets before the extension.</returns>
        /// <remarks>
        /// Two entries whose titles differ only in what a file name cannot carry
        /// ("Part 1: Story", "Part 1? Story"), or two that share a title outright
        /// ("Trailer"), would otherwise be one file: the second download found the
        /// first's file under its name, took it for its own and reported success,
        /// and the second episode never arrived. The date tells them apart where
        /// the scheme does not already carry it; a number does when even that fails.
        /// </remarks>
        public static string Distinct(string fileName, IReadOnlySet<string> takenStems, DateTime? published)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            ArgumentNullException.ThrowIfNull(takenStems);

            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            if (!takenStems.Contains(stem))
            {
                return fileName;
            }

            if (published.HasValue)
            {
                var day = published.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!stem.Contains(day, StringComparison.Ordinal))
                {
                    var dated = stem + " (" + day + ")";
                    if (!takenStems.Contains(dated))
                    {
                        return dated + extension;
                    }
                }
            }

            for (var n = 2; n < 100; n++)
            {
                var numbered = stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
                if (!takenStems.Contains(numbered))
                {
                    return numbered + extension;
                }
            }

            return stem + " (" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ")" + extension;
        }

        /// <summary>
        /// The extension an enclosure's file gets, from its address first and its content type second.
        /// </summary>
        /// <param name="url">The enclosure's address, or null.</param>
        /// <param name="contentType">The content type the feed or the server gave, or null.</param>
        /// <returns>The extension with its dot; ".mp3" when nothing says otherwise.</returns>
        public static string ExtensionFor(string? url, string? contentType)
        {
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var fromPath = Path.GetExtension(uri.AbsolutePath);
                if (LooksLikeExtension(fromPath))
                {
                    return fromPath.ToLowerInvariant();
                }
            }

            if (!string.IsNullOrWhiteSpace(contentType))
            {
                var bare = contentType.Split(';')[0].Trim();
                if (_extensionByContentType.TryGetValue(bare, out var fromType))
                {
                    return fromType;
                }
            }

            return DefaultExtension;
        }

        /// <summary>
        /// A title as a plain file stem: whitespace collapsed, forbidden characters made full-width, nothing a file system would refuse.
        /// </summary>
        /// <param name="title">The title, or null.</param>
        /// <returns>The stem; empty for no title.</returns>
        public static string Plain(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(title.Length);
            foreach (var character in WhitespacePattern().Replace(title.Trim(), " "))
            {
                if (char.IsControl(character))
                {
                    continue;
                }

                builder.Append(_fullWidth.TryGetValue(character, out var replacement) ? replacement : character);
            }

            return builder.ToString().TrimStart('.').TrimEnd('.', ' ');
        }

        /// <summary>
        /// A show's name as its folder's: the plain stem, cut as an episode's file name is so the disk takes it.
        /// </summary>
        /// <param name="title">The show's name, or null.</param>
        /// <returns>The folder name; empty for no name.</returns>
        public static string Folder(string? title)
        {
            return Shorten(Plain(title));
        }

        /// <summary>
        /// A title as the older downloader wrote it: words joined with dashes, most punctuation dropped, commas, apostrophes and curly quotes kept.
        /// </summary>
        /// <param name="title">The title, or null.</param>
        /// <returns>The stem; empty for no title.</returns>
        /// <remarks>
        /// Reproduces 296 of the 297 names one such folder held; the odd one out split
        /// a word on its capital letters, which nothing here tries to guess.
        /// </remarks>
        public static string Hyphenate(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var joined = HyphenatedSeparatorsPattern().Replace(title.Trim(), "-");
            return DashRunsPattern().Replace(joined, "-").Trim('-');
        }

        /// <summary>
        /// A title as the underscoring downloader wrote it: letters, digits, spaces and ' . , ( ) - &amp; kept, every other symbol an underscore, trailing underscores and dots dropped.
        /// </summary>
        /// <param name="title">The title, or null.</param>
        /// <returns>The stem; empty for no title.</returns>
        /// <remarks>
        /// Measured against six folders filed that way: it reproduces every name
        /// the downloader chose and none of the ones a person edited afterwards
        /// ("Chapter 01_" for the feed's "Chapter 1:", a season prefix added by
        /// hand), which is as it should be. Letters outside ASCII are kept.
        /// </remarks>
        public static string Underscore(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(title.Length);
            foreach (var rune in WhitespacePattern().Replace(title.Trim(), " ").EnumerateRunes())
            {
                if (Rune.IsControl(rune))
                {
                    continue;
                }

                bool kept;
                if (rune.IsAscii)
                {
                    var character = (char)rune.Value;
                    kept = char.IsAsciiLetterOrDigit(character) || character == ' ' || UnderscoreKeeps.Contains(character, StringComparison.Ordinal);
                }
                else
                {
                    kept = Rune.IsLetterOrDigit(rune);
                }

                if (kept)
                {
                    builder.Append(rune.ToString());
                }
                else
                {
                    builder.Append('_');
                }
            }

            return builder.ToString().TrimEnd('_').TrimStart('.').TrimEnd('.', ' ');
        }

        private static string NormaliseExtension(string? extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
            {
                return DefaultExtension;
            }

            var dotted = extension.StartsWith('.', StringComparison.Ordinal) ? extension : "." + extension;
            return LooksLikeExtension(dotted) ? dotted.ToLowerInvariant() : DefaultExtension;
        }

        private static bool LooksLikeExtension(string? extension)
        {
            return !string.IsNullOrEmpty(extension) && ExtensionPattern().IsMatch(extension);
        }

        private static string Shorten(string stem)
        {
            if (Encoding.UTF8.GetByteCount(stem) <= MostStemBytes)
            {
                return stem;
            }

            var kept = new StringBuilder();
            var bytes = 0;
            foreach (var rune in stem.EnumerateRunes())
            {
                bytes += rune.Utf8SequenceLength;
                if (bytes > MostStemBytes)
                {
                    break;
                }

                kept.Append(rune.ToString());
            }

            return kept.ToString().TrimEnd('.', ' ', '-');
        }

        [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}(?:[\s_.\-–—|:]|$)", RegexOptions.CultureInvariant)]
        private static partial Regex DatePrefixPattern();

        [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
        private static partial Regex WhitespacePattern();

        [GeneratedRegex(@"[\s:&""?!#/_.\\*<>|]+", RegexOptions.CultureInvariant)]
        private static partial Regex HyphenatedSeparatorsPattern();

        [GeneratedRegex(@"-{2,}", RegexOptions.CultureInvariant)]
        private static partial Regex DashRunsPattern();

        [GeneratedRegex(@"^\.[A-Za-z0-9]{1,5}$", RegexOptions.CultureInvariant)]
        private static partial Regex ExtensionPattern();
    }
}

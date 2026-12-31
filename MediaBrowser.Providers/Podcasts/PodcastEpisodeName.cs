using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What an episode's file name says about where it sits: its season, its number,
    /// its date, and the title that is left.
    /// </summary>
    /// <remarks>
    /// Podcast files are named by whoever downloaded them, and the tags inside are
    /// whatever the publisher's encoder left: a title that repeats the show's name,
    /// "track 1" on every bonus file, a bare year. The name a person gave the file is
    /// the more reliable record of its order. Every pattern here was seen in a real
    /// library, and a bare number is only read as an episode number when it is
    /// zero-padded, three digits long, or followed by a spaced dash: "12 Days of
    /// Christmas" is a title.
    /// </remarks>
    public static partial class PodcastEpisodeName
    {
        /// <summary>
        /// The earliest year a date in a file name is believed.
        /// </summary>
        private const int EarliestPlausibleYear = 1900;

        /// <summary>
        /// How many characters the old tag format (ID3v1) holds for a title.
        /// </summary>
        private const int TagTitleLimit = 30;

        /// <summary>
        /// The shortest title tag taken for one cut at <see cref="TagTitleLimit"/>: a word ending at the limit is often trimmed of its trailing space and a letter or two.
        /// </summary>
        private const int ShortestCutTitle = 28;

        private static readonly Regex[] _numberingPatterns =
        {
            SeasonEpisodePattern(),
            PointedPattern(),
            HundredsPattern(),
            OrdinalWordPattern(),
            ShowCodePattern(),
            LeadingNumberPattern(),
        };

        /// <summary>
        /// The season, number and date a file's name and its folder give it.
        /// </summary>
        /// <param name="path">The episode file's path.</param>
        /// <param name="folderName">The name of the folder the file sits in, when that folder is inside the podcast; null when the file sits directly in the podcast's folder.</param>
        /// <returns>The numbering; a season named by the folder fills in when the file name gives none.</returns>
        public static PodcastEpisodeNumbering ParseFile(string path, string? folderName)
        {
            var fromName = Parse(Path.GetFileNameWithoutExtension(path));
            var season = fromName.Season ?? SeasonOfFolder(folderName);
            return new PodcastEpisodeNumbering(season, fromName.Episode, fromName.Date, fromName.Title);
        }

        /// <summary>
        /// The season, number and date a name gives, and the title left when they are removed.
        /// </summary>
        /// <param name="text">A file name without its extension, or a feed's episode title.</param>
        /// <returns>The numbering; nothing set and the whole name as the title when the name has no recognised numbering.</returns>
        public static PodcastEpisodeNumbering Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new PodcastEpisodeNumbering(null, null, null, string.Empty);
            }

            var whole = text.Trim();
            var rest = whole;

            DateTime? date = null;
            var dated = DatePrefixPattern().Match(rest);
            if (dated.Success && TryDate(dated, out var when))
            {
                date = when;
                rest = rest[dated.Length..];
            }

            int? season = null;
            int? episode = null;
            foreach (var pattern in _numberingPatterns)
            {
                var match = pattern.Match(rest);
                if (!match.Success)
                {
                    continue;
                }

                season = Number(match.Groups["season"]);
                episode = Number(match.Groups["episode"]);
                rest = rest[match.Length..];
                break;
            }

            var title = LeadingSeparatorsPattern().Replace(rest, string.Empty).Trim();
            return new PodcastEpisodeNumbering(season, episode, date, title.Length == 0 ? whole : title);
        }

        /// <summary>
        /// The season a folder's name declares: "Season 3", "Series 2", "Album 67 - Title", "Vol. 4".
        /// </summary>
        /// <param name="folderName">The folder's name, or null.</param>
        /// <returns>The season, or null when the folder is not a season.</returns>
        public static int? SeasonOfFolder(string? folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName))
            {
                return null;
            }

            return Number(FolderSeasonPattern().Match(folderName.Trim()).Groups["season"]);
        }

        /// <summary>
        /// The title an episode is shown under: its tag's, unless the tag only repeats the show.
        /// </summary>
        /// <param name="taggedTitle">The title tag, or null.</param>
        /// <param name="podcastName">The podcast's name.</param>
        /// <param name="album">The album tag, or null.</param>
        /// <param name="path">The episode file's path.</param>
        /// <returns>The tag's title, or the file's name without its extension when the tag is empty or names the podcast.</returns>
        /// <remarks>
        /// Some publishers stamp the show's name in every file's title tag. Twenty-four
        /// episodes all called "The Fitzroy Diaries" are not a list anyone can use,
        /// and the file names, which the person who filed them could see, are.
        /// </remarks>
        public static string ChooseTitle(string? taggedTitle, string? podcastName, string? album, string path)
        {
            var stem = Path.GetFileNameWithoutExtension(path) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(taggedTitle))
            {
                return stem;
            }

            var key = PodcastTitleMatch.Normalise(taggedTitle);
            if (key.Length == 0
                || string.Equals(key, PodcastTitleMatch.Normalise(podcastName), StringComparison.Ordinal)
                || string.Equals(key, PodcastTitleMatch.Normalise(album), StringComparison.Ordinal)
                || IsCutShort(taggedTitle, stem))
            {
                return stem;
            }

            return taggedTitle.Trim();
        }

        /// <summary>
        /// Whether a title tag is the file's name cut short by the old tag format, whose title holds thirty characters.
        /// </summary>
        /// <param name="taggedTitle">The title tag.</param>
        /// <param name="stem">The file's name without its extension.</param>
        /// <returns>True when the tag is at that limit and the file's name runs on past where it stops.</returns>
        /// <remarks>
        /// "AIO005 - Gifts for Madge and" for a file named "005 Gifts for Madge
        /// and Guy" (Adventures in Odyssey, 2026-10-05). Both are read without
        /// their leading episode codes and numbers and without punctuation, and
        /// the file's has to start with the tag's and go further. A tag well short
        /// of the limit is somebody's own shorter title, and is left alone.
        /// </remarks>
        internal static bool IsCutShort(string taggedTitle, string stem)
        {
            var length = taggedTitle.Trim().Length;
            if (length < ShortestCutTitle || length > TagTitleLimit)
            {
                return false;
            }

            var tagged = PodcastTitleMatch.Normalise(LeadingCodePattern().Replace(taggedTitle.Trim(), string.Empty));
            var filed = PodcastTitleMatch.Normalise(LeadingCodePattern().Replace(stem.Trim(), string.Empty));
            return tagged.Length > 0 && filed.Length > tagged.Length && filed.StartsWith(tagged, StringComparison.Ordinal);
        }

        private static int? Number(Group group)
        {
            if (!group.Success)
            {
                return null;
            }

            return int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        }

        private static bool TryDate(Match match, out DateTime when)
        {
            when = default;
            var year = Number(match.Groups["year"]);
            var month = Number(match.Groups["month"]);
            var day = Number(match.Groups["day"]);
            if (year is null || month is null || day is null
                || year < EarliestPlausibleYear || year > 9999
                || month < 1 || month > 12
                || day < 1 || day > DateTime.DaysInMonth(year.Value, month.Value))
            {
                return false;
            }

            when = new DateTime(year.Value, month.Value, day.Value, 0, 0, 0, DateTimeKind.Utc);
            return true;
        }

        /// <summary>Folder names that number the episodes inside them.</summary>
        [GeneratedRegex(@"^(?:Season|Series|Album|Volume|Vol\.?|Book|Disc|S)\s*(?<season>\d{1,3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex FolderSeasonPattern();

        /// <summary>A date the downloader put first: "2026-07-02 - Title".</summary>
        [GeneratedRegex(@"^(?<year>\d{4})-(?<month>\d{2})-(?<day>\d{2})(?:[\s_.\-–—|:]+|$)", RegexOptions.CultureInvariant)]
        private static partial Regex DatePrefixPattern();

        /// <summary>"S1 E3", "S1E03", "S3 08", "Season 4 Episode 9", "Series 2 - Episode 1".</summary>
        [GeneratedRegex(@"^S(?:eason|eries)?\s*(?<season>\d{1,3})\s*[-–—:]?\s*(?:E(?:p(?:isode)?)?\.?\s*(?<episode>\d{1,4})|\s(?<episode>\d{1,4}))(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex SeasonEpisodePattern();

        /// <summary>"Episode 1.3", "Ep 2.4", "1.3": season and episode either side of a point.</summary>
        [GeneratedRegex(@"^(?:(?:Episode|Ep\.?)\s*)?(?<season>\d{1,2})\.(?<episode>\d{1,3})(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex PointedPattern();

        /// <summary>"103 _ Title", "204 | Title": a three-digit code whose first digit is the season, when a bar, colon or underscore follows.</summary>
        [GeneratedRegex(@"^(?<season>[1-9])(?<episode>\d{2})\s*[_|:]\s*", RegexOptions.CultureInvariant)]
        private static partial Regex HundredsPattern();

        /// <summary>"Chapter 01", "Entry #002", "Part 3", "Episode 12", "Ep. 7", "#4": a word that means an ordinal, then the number.</summary>
        [GeneratedRegex(@"^(?:Episode|Ep\.?|Chapter|Part|Entry|No\.?|#)\s*[#_]?\s*(?<episode>\d{1,4})(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex OrdinalWordPattern();

        /// <summary>"MAG 100 - Title": a show's short code in capitals and the episode number, with a separator after.</summary>
        [GeneratedRegex(@"^(?<code>[A-Z]{2,4})\s?(?<episode>\d{1,3})(?=\s*[-–—:|_]\s)", RegexOptions.CultureInvariant)]
        private static partial Regex ShowCodePattern();

        /// <summary>"01 - Title", "1. Title", "001 Title", "03 Title": a number first, then a spaced separator, or a space after a zero-padded or three-digit number.</summary>
        [GeneratedRegex(@"^(?:(?<episode>\d{1,3})\s*[-–—:|_.]\s+|(?<episode>0\d{1,2}|\d{3})\s+)(?=\S)", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingNumberPattern();

        /// <summary>What separates the numbering from the title once the numbering is gone.</summary>
        [GeneratedRegex(@"^[\s_.\-–—|:]+", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingSeparatorsPattern();

        /// <summary>An episode code and number at the start of a title or file name: "AIO005 - ", "005 ", "MAG 1 ", "L01 - ".</summary>
        [GeneratedRegex(@"^\s*(?:[A-Za-z]{1,4}\s?)?\d{1,4}[A-Za-z]?\s*(?:[-–—:|_.]\s*)?", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingCodePattern();
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// The folders a newly added podcast is sorted into, worked out from its feed.
    /// </summary>
    /// <remarks>
    /// Sorted the way people sort a long show by hand: a folder per season, a
    /// folder per spin-off and a folder of extras. The feed says most of it: a season on
    /// every episode, whether an entry is a full episode, a bonus or a trailer,
    /// and titles that repeat for a series inside the show ("Young Leif Part 1"
    /// to 9, "Class of '76 - Part One" to Ten). The answer is a list of routes,
    /// the same rules a person writes by hand, so a podcast sorted this way is
    /// changed the way any other is, and its new episodes follow. What a person
    /// knows and a feed does not (which extras are "Backstage" and which are
    /// "Actual Plays") stays theirs to sort. A wrong folder is worse than a
    /// missing one: an episode a series folder misses lands in its season's
    /// folder, where it was going anyway.
    /// </remarks>
    public static partial class PodcastOrganizer
    {
        /// <summary>
        /// The folder a season's episodes go in.
        /// </summary>
        public const string SeasonFolder = "Season {season}";

        /// <summary>
        /// The folder bonus episodes go in.
        /// </summary>
        public const string BonusFolder = "Bonus";

        /// <summary>
        /// The name of a file the feed's own title already numbers, or that has no number to give.
        /// </summary>
        public const string TitleName = "{title}";

        /// <summary>
        /// How many entries a series needs before it gets a folder: a two-part story is a story, not a series.
        /// </summary>
        private const int FewestInASeries = 3;

        /// <summary>
        /// The most of a podcast's episodes one series may be before it is taken for the show itself.
        /// </summary>
        private const double MostOfTheShow = 0.5;

        /// <summary>
        /// The share that makes "most": of titles opening with their own number, of episodes the feed numbers, of steps up in that numbering.
        /// </summary>
        private const double Most = 0.8;

        /// <summary>
        /// The share of a podcast's episodes that must give a word ("SCP", "MAG", "Chapter") before their number for that word to be the show's own.
        /// </summary>
        private const double MostlyOneWord = 0.3;

        private static readonly TimeSpan _matchTimeout = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Words that only number an episode, never name a series: "Chapter 4" is the show's fourth chapter.
        /// </summary>
        private static readonly HashSet<string> _numberingWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "chapter", "episode", "ep", "part", "pt", "season", "series", "book", "volume", "vol", "act", "issue",
            "no", "number", "bonus", "special", "trailer", "teaser", "live", "free", "preview", "s", "e"
        };

        /// <summary>
        /// Words that count the parts of a series rather than name it, dropped from the end of a name a bare number followed: "The Lost Tapes, Tape 1" is The Lost Tapes, "Mini-Stories: Volume 5" the Mini-Stories.
        /// </summary>
        private static readonly HashSet<string> _counterWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "volume", "vol", "part", "pt", "day", "tape", "episode", "ep", "chapter", "no", "number", "book", "issue",
            "act", "entry", "week", "night", "round", "file", "session", "lesson", "level", "track", "disc", "side"
        };

        /// <summary>
        /// Words that open a series' name as readily as anything else ("The Magnus Protocol"), but are no name alone.
        /// </summary>
        private static readonly HashSet<string> _articles = new(StringComparer.OrdinalIgnoreCase) { "the", "a", "an" };

        /// <summary>
        /// Gets the route that keeps trailers out, as EchoFin's "Skip trailers and announcements" switch writes it.
        /// </summary>
        /// <remarks>EchoFin finds the switch's two routes by these exact values; changing them turns the switch off for every podcast that has them.</remarks>
        public static PodcastRoute SkipTrailers => new() { Type = "trailer", Skip = true };

        /// <summary>
        /// Gets the route that keeps announcements out, as EchoFin's "Skip trailers and announcements" switch writes it.
        /// </summary>
        public static PodcastRoute SkipAnnouncements => new() { Title = @"\bannounc", Skip = true };

        /// <summary>
        /// Whether a podcast's routes keep out its trailers and announcements: both of the switch's routes are there.
        /// </summary>
        /// <remarks>
        /// The switch is the choice of whoever adds a show, kept as these two routes so that the routes stay the one record of
        /// what a podcast keeps out. Each is matched by every value it has, as EchoFin matches them.
        /// </remarks>
        /// <param name="routes">The podcast's routes.</param>
        /// <returns>True when both routes are there.</returns>
        public static bool SkipsTrailers(IEnumerable<PodcastRoute>? routes)
        {
            var listed = (routes ?? Array.Empty<PodcastRoute>()).Where(route => route is not null).ToList();
            return listed.Any(route => SameRoute(route, SkipTrailers)) && listed.Any(route => SameRoute(route, SkipAnnouncements));
        }

        /// <summary>
        /// A podcast's routes with the switch's two put first, or taken out; every other route stays, in its order.
        /// </summary>
        /// <param name="routes">The podcast's routes; null for none.</param>
        /// <param name="skipped">Whether trailers and announcements are kept out.</param>
        /// <returns>The routes.</returns>
        public static PodcastRoute[] WithTrailers(IEnumerable<PodcastRoute>? routes, bool skipped)
        {
            var rest = (routes ?? Array.Empty<PodcastRoute>())
                .Where(route => route is not null && !SameRoute(route, SkipTrailers) && !SameRoute(route, SkipAnnouncements));
            return (skipped ? new[] { SkipTrailers, SkipAnnouncements }.Concat(rest) : rest).ToArray();
        }

        /// <summary>
        /// Works out how a podcast's episodes are sorted into folders.
        /// </summary>
        /// <param name="entries">Every entry the podcast's feed lists.</param>
        /// <param name="podcastName">The podcast's name, which a series' name does not repeat.</param>
        /// <returns>The routes, in the order they are tried, and the series found.</returns>
        public static PodcastOrganizePlan Plan(IReadOnlyList<PodcastFeedEpisode> entries, string? podcastName)
        {
            ArgumentNullException.ThrowIfNull(entries);

            var listed = entries.Where(entry => entry is not null).ToList();
            var routes = new List<PodcastRoute> { SkipTrailers, SkipAnnouncements };
            var kept = listed.Where(entry => PodcastFiling.FirstMatch(routes, entry).Route is null).ToList();

            var showWord = ShowWord(kept);
            var series = FindSeries(kept, podcastName, showWord);
            foreach (var (folder, pattern, _) in series)
            {
                routes.Add(new PodcastRoute { Title = pattern, Folder = folder, Name = TitleName, KeepFeedTitle = true });
            }

            var inSeries = new HashSet<PodcastFeedEpisode>(series.SelectMany(found => found.Entries), ReferenceEqualityComparer.Instance);
            var rest = kept.Where(entry => !inSeries.Contains(entry)).ToList();
            if (rest.Any(IsBonus))
            {
                routes.Add(new PodcastRoute { Type = "bonus", Folder = BonusFolder, Name = TitleName, KeepFeedTitle = true });
            }

            var main = rest.Where(entry => !IsBonus(entry)).ToList();
            var seasons = PodcastFiling.Seasons(listed);
            var name = NameFor(main, showWord);
            var bySeason = main.Select(entry => PodcastFiling.SeasonOf(entry, seasons)).Where(season => season.HasValue).Distinct().Count() >= 2;
            if (bySeason)
            {
                AddWithFallback(routes, SeasonFolder, name);
            }

            AddWithFallback(routes, PodcastFiling.PodcastFolder, name);
            return new PodcastOrganizePlan(routes, series.Select(found => found.Folder).ToList(), bySeason);
        }

        // Whether two routes say the same thing, an absent text and an empty
        // one alike: a route read back from the order's file has no text where
        // one sent from an app had none.
        private static bool SameRoute(PodcastRoute route, PodcastRoute other)
        {
            return string.Equals(route.Title ?? string.Empty, other.Title ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(route.Description ?? string.Empty, other.Description ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(route.Type ?? string.Empty, other.Type ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(route.Feed ?? string.Empty, other.Feed ?? string.Empty, StringComparison.Ordinal)
                && route.Skip == other.Skip
                && string.Equals(route.Folder ?? string.Empty, other.Folder ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(route.Name ?? string.Empty, other.Name ?? string.Empty, StringComparison.Ordinal)
                && route.KeepFeedTitle == other.KeepFeedTitle;
        }

        private static void AddWithFallback(List<PodcastRoute> routes, string folder, string name)
        {
            routes.Add(new PodcastRoute { Folder = folder, Name = name, KeepFeedTitle = true });
            if (!string.Equals(name, TitleName, StringComparison.Ordinal))
            {
                // An episode the feed gives no number goes beside the others,
                // under its title.
                routes.Add(new PodcastRoute { Folder = folder, Name = TitleName, KeepFeedTitle = true });
            }
        }

        // What the show's own episodes' files are called: their titles as
        // they are when most open with a running number of their own
        // ("Chapter 45: The Builder", "MAG 161 - Dwelling"); otherwise the
        // feed's episode number first, as wide as nearly all of them need
        // (one stray "161" among numbers up to 60 does not widen them all),
        // so the files sort in order wherever they are listed by name.
        private static string NameFor(IReadOnlyList<PodcastFeedEpisode> main, string? showWord)
        {
            if (main.Count == 0)
            {
                return TitleName;
            }

            var own = main
                .OrderBy(entry => entry.PublishedAt ?? DateTime.MaxValue)
                .Select(entry => OwnNumber(entry.Title, showWord))
                .Where(number => number.HasValue)
                .Select(number => number!.Value)
                .ToList();
            if (own.Count >= Most * main.Count && Rises(own))
            {
                return TitleName;
            }

            var numbers = main.Where(entry => entry.EpisodeNumber.HasValue).Select(entry => entry.EpisodeNumber!.Value).Order().ToList();
            if (numbers.Count == 0 || numbers.Count < Most * main.Count)
            {
                return TitleName;
            }

            var nearlyAll = numbers[Math.Min(numbers.Count - 1, (int)(0.98 * numbers.Count))];
            var width = Math.Clamp(nearlyAll.ToString(CultureInfo.InvariantCulture).Length, 2, 4);
            return "{episode:" + width.ToString(CultureInfo.InvariantCulture) + "} - " + TitleName;
        }

        // The running number a title opens with: "Chapter 45", "MAG 161 -",
        // or the show's own word and a number ("MAG 1 Angler Fish").
        private static int? OwnNumber(string? title, string? showWord)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            if (PodcastEpisodeName.Parse(title).Episode is { } numbered)
            {
                return numbered;
            }

            if (showWord is null)
            {
                return null;
            }

            var match = Regex.Match(title.Trim(), "^" + Regex.Escape(showWord) + @"[\s\-]*(?<number>\d{1,4})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _matchTimeout);
            return match.Success ? int.Parse(match.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture) : null;
        }

        // Whether numbers read in release order mostly go up: a running
        // number does, an SCP designation does not.
        private static bool Rises(IReadOnlyList<int> numbers)
        {
            if (numbers.Count < 2)
            {
                return numbers.Count == 1;
            }

            var up = 0;
            for (var index = 1; index < numbers.Count; index++)
            {
                if (numbers[index] >= numbers[index - 1])
                {
                    up++;
                }
            }

            return up >= Most * (numbers.Count - 1);
        }

        // The word most of the show's titles give before their number ("SCP"
        // in "SCP-087", "MAG" in "MAG 161"): a series' name never starts
        // with it followed by a number.
        private static string? ShowWord(IReadOnlyList<PodcastFeedEpisode> entries)
        {
            var commonest = entries
                .Select(entry => ShowWordPattern().Match(entry.Title?.Trim() ?? string.Empty))
                .Where(match => match.Success)
                .GroupBy(match => match.Groups["word"].Value, StringComparer.OrdinalIgnoreCase)
                .Select(group => (Word: group.Key, Count: group.Count()))
                .OrderByDescending(word => word.Count)
                .FirstOrDefault();
            return commonest.Word is not null && commonest.Count >= MostlyOneWord * entries.Count ? commonest.Word : null;
        }

        private static List<(string Folder, string Pattern, List<PodcastFeedEpisode> Entries)> FindSeries(IReadOnlyList<PodcastFeedEpisode> entries, string? podcastName, string? showWord)
        {
            var podcastKey = PodcastTitleMatch.Normalise(podcastName ?? string.Empty);
            var candidates = new Dictionary<string, (string Name, List<PodcastFeedEpisode> Entries)>(StringComparer.Ordinal);
            foreach (var entry in entries.OrderBy(entry => entry.PublishedAt ?? DateTime.MaxValue))
            {
                var name = SeriesName(entry.Title, showWord, podcastName, podcastKey);
                if (name is null)
                {
                    continue;
                }

                var key = PodcastTitleMatch.Normalise(name);
                if (!candidates.TryGetValue(key, out var candidate))
                {
                    candidate = (name, new List<PodcastFeedEpisode>());
                    candidates[key] = candidate;
                }

                candidate.Entries.Add(entry);
            }

            var series = new List<(string Folder, string Pattern, List<PodcastFeedEpisode> Entries)>();
            foreach (var (name, marked) in candidates.Values)
            {
                if (marked.Count < FewestInASeries || marked.Count > MostOfTheShow * entries.Count)
                {
                    continue;
                }

                // The route takes every title opening with the series' name, so
                // "The Magnus Protocol - Season 1 Epilogue" follows its numbered
                // siblings; the series is measured by what the route would take.
                var pattern = SeriesPattern(name, showWord, podcastName);
                var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _matchTimeout);
                var taken = entries.Where(entry => regex.IsMatch(entry.Title ?? string.Empty)).ToList();
                if (taken.Count > MostOfTheShow * entries.Count)
                {
                    continue;
                }

                series.Add((FolderFor(name), pattern, taken));
            }

            // A longer name is tried first, so "Shift Notes Live" is not taken for "Shift Notes".
            return series.OrderByDescending(found => found.Pattern.Length).ThenBy(found => found.Folder, StringComparer.Ordinal).ToList();
        }

        // The series a title belongs to by its wording: the words before a
        // part or episode number, less the show's own word and name; null
        // when the title names none.
        private static string? SeriesName(string? title, string? showWord, string? podcastName, string podcastKey)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var text = WhitespacePattern().Replace(title, " ").Trim();
            var bare = false;
            Match marked;
            try
            {
                marked = PartMarkerPattern().Match(text);
                if (!marked.Success)
                {
                    marked = BareNumberPattern().Match(text);
                    bare = true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }

            if (!marked.Success)
            {
                return null;
            }

            var name = TrailingJunkPattern().Replace(marked.Groups["name"].Value, string.Empty).Trim();
            name = LeadingTagsPattern().Replace(name, string.Empty).Trim();
            if (bare)
            {
                // The word that counted the number goes with it, and having one
                // ("Mini-Stories: Volume 5") is as good a sign of a series as a
                // name of two words.
                var last = LastWordPattern().Match(name);
                if (last.Success && _counterWords.Contains(last.Groups["word"].Value))
                {
                    name = TrailingJunkPattern().Replace(name[..last.Index], string.Empty).Trim();
                    bare = false;
                }
            }

            // The show's own word followed by a number is the show's own
            // numbering: "SCP-1730" in four parts is one SCP story,
            // "MAG 80.1 - Season 2 Q+A" an episode of The Magnus Archives.
            if (showWord is not null)
            {
                var afterWord = Regex.Match(name, "^" + Regex.Escape(showWord) + @"\b\W*(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _matchTimeout);
                if (afterWord.Success)
                {
                    var rest = afterWord.Groups["rest"].Value;
                    if (rest.Length == 0 || char.IsDigit(rest[0]))
                    {
                        return null;
                    }

                    name = rest.Trim();
                }
            }

            // A series named after the podcast is named without it:
            // "Midnight Burger Interludes" is the Interludes.
            if (!string.IsNullOrWhiteSpace(podcastName) && podcastKey.Length > 0)
            {
                var afterPodcast = Regex.Match(name, "^" + Words(podcastName) + @"(?!\w)\W*(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _matchTimeout);
                if (afterPodcast.Success)
                {
                    name = afterPodcast.Groups["rest"].Value.Trim();
                }
            }

            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => NotAWordPattern().Replace(word, string.Empty)).Where(word => word.Length > 0).ToList();
            if (words.Count == 0
                || words.All(word => _numberingWords.Contains(word) || _articles.Contains(word))
                || _numberingWords.Contains(words[0])
                || name.Count(char.IsLetter) < 3
                || name.Any(character => character is '"' or '“' or '”')
                || string.Equals(PodcastTitleMatch.Normalise(name), podcastKey, StringComparison.Ordinal)

                // A word and a bare number ("Top 10: ...") is a title as often
                // as a series; it takes two words to be a name ("Rusty Fears 4").
                || (bare && words.Count < 2))
            {
                return null;
            }

            return name;
        }

        private static string SeriesPattern(string name, string? showWord, string? podcastName)
        {
            var pattern = "^";
            if (showWord is not null)
            {
                pattern += "(?:" + Regex.Escape(showWord) + @"\W+)?";
            }

            if (!string.IsNullOrWhiteSpace(podcastName))
            {
                pattern += "(?:" + Words(podcastName) + @"\W+)?";
            }

            return pattern + Words(name) + @"(?!\w)";
        }

        // A name as a pattern that takes it however it is punctuated: "Class
        // of '76" matches "Class Of '76" and "Class of 76".
        private static string Words(string name)
        {
            return string.Join(@"\W+", NotAWordPattern().Split(name).Where(word => word.Length > 0).Select(Regex.Escape));
        }

        // The folder a series is filed in: its name as the feed writes it,
        // made safe for a folder, and never one Jellyfin would skip.
        private static string FolderFor(string name)
        {
            var folder = WhitespacePattern().Replace(PodcastFileNames.Tidy(name), " ").Trim().TrimEnd('.');
            if (folder.Length == 0)
            {
                folder = "Series";
            }

            return PodcastFiling.ExtrasFolderNames.Contains(folder) ? folder + " Episodes" : folder;
        }

        private static bool IsBonus(PodcastFeedEpisode entry)
        {
            return string.Equals(entry.EpisodeType, "bonus", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// "Young Leif Part 1", "Class of '76 - Part One", "Serapis Pt. 2", "Situationally Comedic Persons #3".
        /// </summary>
        /// <returns>The pattern.</returns>
        [GeneratedRegex(@"^(?<name>.+?)[\s\-–—:,(\[]*(?:\bPart\s+(?<number>\d+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty)\b|\b(?:Pt\.?|Chapter|Episode|Ep\.?|No\.)\s*(?<number>\d+)\b|#\s*(?<number>\d+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
        private static partial Regex PartMarkerPattern();

        /// <summary>
        /// "The Magnus Protocol 1 – First Shift", "Rusty Fears 4 - Nazar", "Welcome to the Horizon 2.1: New in Town".
        /// </summary>
        /// <returns>The pattern.</returns>
        [GeneratedRegex(@"^(?<name>[^\d]+?)\s+(?<number>\d{1,3})(?:\.\d{1,3})?\s*(?:[-–—:|]|$)", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex BareNumberPattern();

        [GeneratedRegex(@"^(?<word>[A-Za-z]{2,12})[\s\-]*\d", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex ShowWordPattern();

        [GeneratedRegex(@"[\s\-–—:,.!?""“”'‘’(\[]+$", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex TrailingJunkPattern();

        [GeneratedRegex(@"^(?:\[[^\]]*\]\s*)+", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex LeadingTagsPattern();

        [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex NotAWordPattern();

        [GeneratedRegex(@"(?<word>[\p{L}]+)\W*$", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex LastWordPattern();

        [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, 1000)]
        private static partial Regex WhitespacePattern();
    }
}

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Where a podcast's new episodes are filed and what they are called, by the podcast's routes.
    /// </summary>
    /// <remarks>
    /// Somebody who sorts a podcast into folders of their own has to have new
    /// episodes arrive in those folders, under names like the ones beside them,
    /// or following the podcast undoes the sorting: Mission to Zyxx's following
    /// was paused for exactly that (2026-09-30). A route picks entries by title,
    /// show notes and the kind of entry the feed says it is, and names a folder
    /// and a file-name template; the first route an entry matches is used.
    /// A folder or a name can carry the entry's season and episode as
    /// {season} and {episode} ("Season {season}", "{episode:2} - {title}"); a
    /// route whose folder or name asks for one the entry does not have does not
    /// take it, so the next route is tried.
    /// </remarks>
    public static partial class PodcastFiling
    {
        /// <summary>
        /// The folder a route names to file into the podcast's own folder.
        /// </summary>
        public const string PodcastFolder = ".";

        private const string NumberToken = "{number}";

        private const string SeasonToken = "{season";

        private const string EpisodeToken = "{episode";

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        /// <summary>
        /// The width a {number} starts at in a folder that has none to learn from.
        /// </summary>
        private const int DefaultNumberWidth = 2;

        private static readonly TimeSpan _matchTimeout = TimeSpan.FromSeconds(1);

        private static readonly string[] _entryTypes = { "full", "bonus", "trailer" };

        /// <summary>
        /// What no file system takes in a file name, and what Windows refuses besides.
        /// </summary>
        private static readonly SearchValues<char> _notInAFileName = SearchValues.Create("\0/\\:*?\"<>|");

        /// <summary>
        /// The same, less the two separators a folder below a folder is named with.
        /// </summary>
        private static readonly SearchValues<char> _notInAFolderPath = SearchValues.Create("\0:*?\"<>|");

        /// <summary>
        /// The folder names Jellyfin takes for a film's extras, in every library:
        /// such a folder and everything in it is skipped, with no line in the log
        /// (<c>NamingOptions.VideoExtraRules</c>, <c>CoreResolutionIgnoreRule</c>).
        /// </summary>
        /// <remarks>
        /// Found sorting The Magnus Archives and SCP Archives (2026-10-06):
        /// "Interviews" and "Behind the Scenes" folders were invisible, every
        /// episode in them gone from the library until they were renamed.
        /// "sample" joined Jellyfin's list in 12.2 (upstream PR #17964), so a
        /// show's folder of that name is renamed the same way.
        /// </remarks>
        private static readonly HashSet<string> _extrasFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "trailers", "backdrops", "theme-music", "behind the scenes", "deleted scenes", "interviews", "scenes",
            "sample", "samples", "shorts", "featurettes", "extras", "extra", "other", "clips"
        };

        /// <summary>
        /// Gets the folder names Jellyfin skips as a film's extras, compared without case.
        /// </summary>
        public static IReadOnlySet<string> ExtrasFolderNames => _extrasFolderNames;

        /// <summary>
        /// Checks that every route can be followed, before any is stored.
        /// </summary>
        /// <param name="routes">The routes, in the order they are tried.</param>
        /// <exception cref="ArgumentException">A route names a folder outside the podcast's, a pattern that does not read, an unknown kind of entry, or a template it cannot fill.</exception>
        public static void Validate(IReadOnlyList<PodcastRoute> routes)
        {
            ArgumentNullException.ThrowIfNull(routes);
            for (var index = 0; index < routes.Count; index++)
            {
                var where = string.Format(CultureInfo.InvariantCulture, "Route {0}", index + 1);
                var route = routes[index] ?? throw new ArgumentException(where + " is empty.", nameof(routes));
                if (route.Skip)
                {
                    if (route.Folder is not null || route.Name is not null)
                    {
                        throw new ArgumentException(where + ": a route that skips its entries names no folder and no file name.", nameof(routes));
                    }

                    if (route.Title is null && route.Description is null && route.Type is null && route.Feed is null)
                    {
                        throw new ArgumentException(where + ": a route that skips its entries has to say which: by title, show notes, kind of entry or feed.", nameof(routes));
                    }
                }
                else if (!IsFolderInside(route.Folder))
                {
                    throw new ArgumentException(where + ": the folder has to be one inside the podcast's own, named relative to it, or \".\" for the podcast's own.", nameof(routes));
                }
                else
                {
                    CheckFolder(route.Folder!, where);
                }

                if (route.Feed is not null && string.IsNullOrWhiteSpace(route.Feed))
                {
                    throw new ArgumentException(where + ": the feed's label cannot be blank; leave it out for any feed.", nameof(routes));
                }

                var title = Compile(route.Title, where + "'s title pattern");
                Compile(route.Description, where + "'s show notes pattern");
                if (route.Type is not null
                    && route.Type.Split('|').Any(kind => !_entryTypes.Contains(kind.Trim(), StringComparer.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException(where + ": the kind of entry has to be full, bonus or trailer.", nameof(routes));
                }

                CheckTemplate(route.Name, title, where);
            }
        }

        /// <summary>
        /// Checks that every feed a route names is one the podcast follows.
        /// </summary>
        /// <param name="routes">The routes.</param>
        /// <param name="labels">The labels of the podcast's feeds.</param>
        /// <exception cref="ArgumentException">A route names a feed no feed is labelled.</exception>
        public static void ValidateFeeds(IReadOnlyList<PodcastRoute> routes, IEnumerable<string?> labels)
        {
            ArgumentNullException.ThrowIfNull(routes);
            ArgumentNullException.ThrowIfNull(labels);

            var known = labels.Where(label => !string.IsNullOrWhiteSpace(label)).Select(label => label!.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < routes.Count; index++)
            {
                var feed = routes[index]?.Feed;
                if (feed is not null && !known.Contains(feed.Trim()))
                {
                    throw new ArgumentException(
                        string.Format(CultureInfo.InvariantCulture, "Route {0} names the feed \"{1}\", and no feed of this podcast is labelled that.", index + 1, feed.Trim()),
                        nameof(routes));
                }
            }
        }

        /// <summary>
        /// Checks where an entry asked for by name is to go.
        /// </summary>
        /// <param name="wanted">The entry and its place.</param>
        /// <exception cref="ArgumentException">The id is missing, the folder is outside the podcast's or one Jellyfin skips, or the name leaves nothing a file can be called.</exception>
        public static void ValidatePlacement(PodcastWantedEntry wanted)
        {
            ArgumentNullException.ThrowIfNull(wanted);

            if (string.IsNullOrWhiteSpace(wanted.Id))
            {
                throw new ArgumentException("An entry asked for needs its id.", nameof(wanted));
            }

            if (wanted.Folder is not null)
            {
                if (!IsFolderInside(wanted.Folder) || wanted.Folder.Contains('{', StringComparison.Ordinal))
                {
                    throw new ArgumentException("The folder has to be one inside the podcast's own, named relative to it.", nameof(wanted));
                }

                if (SkippedFolder(wanted.Folder) is { } skipped)
                {
                    throw new ArgumentException(SkippedFolderSentence(skipped), nameof(wanted));
                }
            }

            if (wanted.Name is not null && PodcastFileNames.Tidy(WhitespacePattern().Replace(wanted.Name, " ").Trim()).Length == 0)
            {
                throw new ArgumentException("The name leaves nothing a file can be called.", nameof(wanted));
            }
        }

        /// <summary>
        /// The season each entry is filed under: its own, or the season the podcast had already reached when it came out, whichever is later.
        /// </summary>
        /// <param name="entries">Every entry the podcast's feeds list, not just the ones about to be fetched: a season is read against what came before it.</param>
        /// <returns>Each entry's season, or null for one with none to go by.</returns>
        /// <remarks>
        /// Feeds mislabel seasons. SCP Archives tags a dozen 2022-2024 episodes
        /// season 1 in the middle of seasons 5 to 7 (SCP-3673, Class of '76
        /// Parts Nine and Ten as season 1 episodes 175 and 176), so a folder per
        /// season taken at its word files them with episodes from 2019. A season
        /// never goes backwards here: an entry is in its own season or the
        /// highest any earlier entry was in, whichever is higher, and an entry
        /// with no season is in the one the podcast had reached. Trailers do not
        /// move the reckoning: a promotion tagged with next year's season would
        /// file everything after it there. An entry with no date is taken at its
        /// word, having nothing to be read against.
        /// </remarks>
        public static IReadOnlyDictionary<PodcastFeedEpisode, int?> Seasons(IEnumerable<PodcastFeedEpisode> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);

            var seasons = new Dictionary<PodcastFeedEpisode, int?>(ReferenceEqualityComparer.Instance);
            var listed = entries.Where(entry => entry is not null).ToList();
            int? reached = null;
            foreach (var sameMoment in listed.Where(entry => entry.PublishedAt.HasValue).GroupBy(entry => entry.PublishedAt!.Value).OrderBy(group => group.Key))
            {
                // Entries out at the same moment are read against what came
                // before them, not against each other.
                var before = reached;
                foreach (var entry in sameMoment)
                {
                    seasons[entry] = entry.SeasonNumber is { } own ? Math.Max(own, before ?? own) : before;
                }

                foreach (var entry in sameMoment)
                {
                    if (entry.SeasonNumber is { } own && !string.Equals(entry.EpisodeType, "trailer", StringComparison.OrdinalIgnoreCase))
                    {
                        reached = Math.Max(reached ?? own, own);
                    }
                }
            }

            foreach (var entry in listed.Where(entry => !entry.PublishedAt.HasValue))
            {
                seasons[entry] = entry.SeasonNumber;
            }

            return seasons;
        }

        /// <summary>
        /// Where each entry is filed and what it is called, numbering new files in the order the entries came out.
        /// </summary>
        /// <param name="routes">The podcast's routes, in the order they are tried.</param>
        /// <param name="entries">The entries about to be fetched.</param>
        /// <param name="podcastPath">The podcast's own folder.</param>
        /// <param name="stemsIn">The names, without extension, of the episode files a folder holds now.</param>
        /// <param name="labelOf">The label of the feed each entry comes from, for routes that name one; null when no entry has one.</param>
        /// <param name="placements">Entries asked for by name with a folder or a name of their own, by entry id; these go there, whatever the routes say.</param>
        /// <param name="seasons">The season each entry is filed under (see <see cref="Seasons"/>); null to take each entry's own.</param>
        /// <returns>A place for every entry a route or a placement settles; an entry with neither goes where it always did.</returns>
        public static IReadOnlyDictionary<PodcastFeedEpisode, PodcastFilingPlace> Place(
            IReadOnlyList<PodcastRoute> routes,
            IEnumerable<PodcastFeedEpisode> entries,
            string podcastPath,
            Func<string, IReadOnlyCollection<string>> stemsIn,
            Func<PodcastFeedEpisode, string?>? labelOf = null,
            IReadOnlyDictionary<string, PodcastWantedEntry>? placements = null,
            IReadOnlyDictionary<PodcastFeedEpisode, int?>? seasons = null)
        {
            ArgumentNullException.ThrowIfNull(routes);
            ArgumentNullException.ThrowIfNull(entries);
            ArgumentException.ThrowIfNullOrWhiteSpace(podcastPath);
            ArgumentNullException.ThrowIfNull(stemsIn);

            var places = new Dictionary<PodcastFeedEpisode, PodcastFilingPlace>(ReferenceEqualityComparer.Instance);
            var counters = new Dictionary<string, (int Next, int Width)>(StringComparer.OrdinalIgnoreCase);
            var root = Path.GetFullPath(podcastPath);
            foreach (var entry in entries.OrderBy(entry => entry.PublishedAt ?? DateTime.MaxValue).ThenBy(entry => entry.Title, StringComparer.Ordinal))
            {
                var season = SeasonOf(entry, seasons);
                var (route, titleMatch) = FirstMatch(routes, entry, labelOf?.Invoke(entry), seasons);
                PodcastWantedEntry? placement = null;
                if (placements is not null && entry.Key is { } entryKey)
                {
                    placements.TryGetValue(entryKey, out placement);
                }

                if (placement is not null && (placement.Name is not null || placement.Folder is not null))
                {
                    // Asked for by name, to go where the asker says: a folder
                    // numbered by hand has room only they know of ("14.5").
                    var folderName = placement.Folder ?? route?.Folder;
                    var target = folderName is null ? root : Resolve(root, folderName, season, entry.EpisodeNumber);
                    if (target is null)
                    {
                        continue;
                    }

                    if (placement.Name is null)
                    {
                        places[entry] = new PodcastFilingPlace(target, null, null);
                        continue;
                    }

                    var given = WhitespacePattern().Replace(placement.Name, " ").Trim();
                    var givenStem = PodcastFileNames.Tidy(given);
                    if (givenStem.Length > 0)
                    {
                        places[entry] = new PodcastFilingPlace(target, givenStem, given);
                    }

                    continue;
                }

                if (route is null || route.Skip || route.Folder is null)
                {
                    continue;
                }

                var folder = Resolve(root, route.Folder, season, entry.EpisodeNumber);
                if (folder is null)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(route.Name))
                {
                    places[entry] = new PodcastFilingPlace(folder, null, null);
                    continue;
                }

                string? number = null;
                var at = route.Name.IndexOf(NumberToken, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    var prefix = route.Name[..at];
                    var key = folder + "\n" + prefix;
                    if (!counters.TryGetValue(key, out var counter))
                    {
                        counter = FirstFree(stemsIn(folder), prefix);
                    }

                    number = counter.Next.ToString(CultureInfo.InvariantCulture).PadLeft(counter.Width, '0');
                    counters[key] = (counter.Next + 1, counter.Width);
                }

                var written = WhitespacePattern().Replace(Render(route.Name, entry, titleMatch, number, season), " ").Trim();
                var stem = PodcastFileNames.Tidy(written);
                if (stem.Length == 0)
                {
                    continue;
                }

                places[entry] = new PodcastFilingPlace(folder, stem, route.KeepFeedTitle ? null : written);
            }

            return places;
        }

        /// <summary>
        /// The entries the routes keep out: those whose first matching route skips.
        /// </summary>
        /// <param name="routes">The routes, in order.</param>
        /// <param name="entries">The entries.</param>
        /// <param name="labelOf">The label of the feed each entry comes from; null when no entry has one.</param>
        /// <param name="seasons">The season each entry is filed under, as <see cref="Place"/> is given it, so both see the same first match.</param>
        /// <returns>The entries not to fetch unasked.</returns>
        public static IReadOnlyCollection<PodcastFeedEpisode> Excluded(
            IReadOnlyList<PodcastRoute> routes,
            IEnumerable<PodcastFeedEpisode> entries,
            Func<PodcastFeedEpisode, string?>? labelOf = null,
            IReadOnlyDictionary<PodcastFeedEpisode, int?>? seasons = null)
        {
            ArgumentNullException.ThrowIfNull(routes);
            ArgumentNullException.ThrowIfNull(entries);

            var excluded = new List<PodcastFeedEpisode>();
            if (!routes.Any(route => route is { Skip: true }))
            {
                return excluded;
            }

            foreach (var entry in entries)
            {
                if (FirstMatch(routes, entry, labelOf?.Invoke(entry), seasons).Route is { Skip: true })
                {
                    excluded.Add(entry);
                }
            }

            return excluded;
        }

        /// <summary>
        /// Whether any route numbers the files it names, {number} being one more than the highest in the folder.
        /// </summary>
        /// <remarks>
        /// Such numbers follow the order files arrive in, so a back catalogue that
        /// takes more than one pass must arrive oldest first for them to follow
        /// the order the episodes came out in.
        /// </remarks>
        /// <param name="routes">The routes.</param>
        /// <returns>True when one does.</returns>
        public static bool NumbersFiles(IReadOnlyList<PodcastRoute> routes)
        {
            ArgumentNullException.ThrowIfNull(routes);

            return routes.Any(route => route is { Skip: false, Name: { } name } && name.Contains(NumberToken, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The first route an entry matches, and what its title pattern found.
        /// </summary>
        /// <param name="routes">The routes, in order.</param>
        /// <param name="entry">The entry.</param>
        /// <param name="feedLabel">The label of the feed the entry comes from, or null for the podcast's own feed when it is the only one.</param>
        /// <param name="seasons">The season each entry is filed under; null to take the entry's own.</param>
        /// <returns>The route, or null when none matches; the title match, or null when the route has no title pattern.</returns>
        internal static (PodcastRoute? Route, Match? TitleMatch) FirstMatch(
            IReadOnlyList<PodcastRoute> routes,
            PodcastFeedEpisode entry,
            string? feedLabel = null,
            IReadOnlyDictionary<PodcastFeedEpisode, int?>? seasons = null)
        {
            foreach (var route in routes)
            {
                if (route is null)
                {
                    continue;
                }

                if (route.Feed is not null && !string.Equals(route.Feed.Trim(), feedLabel?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (route.Type is not null
                    && (entry.EpisodeType is null
                        || !route.Type.Split('|').Any(kind => string.Equals(kind.Trim(), entry.EpisodeType, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                // A folder per season cannot take an entry with no season, nor
                // a name with the episode's number one with no number: the next
                // route is tried, so a podcast can say where those go instead.
                if ((Asks(route, SeasonToken) && SeasonOf(entry, seasons) is null)
                    || (Asks(route, EpisodeToken) && entry.EpisodeNumber is null))
                {
                    continue;
                }

                Match? titleMatch = null;
                try
                {
                    if (route.Title is not null)
                    {
                        titleMatch = Regex.Match(entry.Title ?? string.Empty, route.Title, Options, _matchTimeout);
                        if (!titleMatch.Success)
                        {
                            continue;
                        }
                    }

                    if (route.Description is not null
                        && !Regex.IsMatch(entry.Description ?? string.Empty, route.Description, Options, _matchTimeout))
                    {
                        continue;
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    // A pattern that cannot decide in time decides nothing: the
                    // next route is tried, and an entry no route takes goes where
                    // it always did.
                    continue;
                }

                return (route, titleMatch);
            }

            return (null, null);
        }

        /// <summary>
        /// The folder a route files an entry in, relative to the podcast's own.
        /// </summary>
        /// <param name="route">The route the entry matched, or null.</param>
        /// <param name="entry">The entry.</param>
        /// <param name="season">The season the entry is filed under.</param>
        /// <param name="podcastPath">The podcast's own folder.</param>
        /// <returns>The folder, or an empty string for the podcast's own folder and for an entry no route files.</returns>
        internal static string FolderOf(PodcastRoute? route, PodcastFeedEpisode entry, int? season, string podcastPath)
        {
            if (route is not { Skip: false, Folder: { } folder })
            {
                return string.Empty;
            }

            var root = Path.GetFullPath(podcastPath);
            var resolved = Resolve(root, folder, season, entry.EpisodeNumber);
            if (resolved is null || string.Equals(resolved, root, StringComparison.Ordinal))
            {
                return string.Empty;
            }

            return Path.GetRelativePath(root, resolved);
        }

        /// <summary>
        /// The season an entry is filed under.
        /// </summary>
        /// <param name="entry">The entry.</param>
        /// <param name="seasons">The seasons worked out for the podcast, or null.</param>
        /// <returns>The season from <paramref name="seasons"/> when it has the entry, else the entry's own.</returns>
        internal static int? SeasonOf(PodcastFeedEpisode entry, IReadOnlyDictionary<PodcastFeedEpisode, int?>? seasons)
        {
            return seasons is not null && seasons.TryGetValue(entry, out var season) ? season : entry.SeasonNumber;
        }

        /// <summary>
        /// The number a {number} after <paramref name="prefix"/> takes next in a folder, and its width.
        /// </summary>
        /// <param name="stems">The names of the folder's files.</param>
        /// <param name="prefix">The template's words before {number}.</param>
        /// <returns>One more than the highest number found after the prefix, at the widest width found; 1 at width 2 when none is.</returns>
        /// <remarks>Only the whole number counts: "Mailbag 4.5" is 4.</remarks>
        internal static (int Next, int Width) FirstFree(IReadOnlyCollection<string> stems, string prefix)
        {
            var pattern = new Regex("^" + Regex.Escape(prefix) + "(?<number>[0-9]+)", Options, _matchTimeout);
            var highest = 0;
            var width = 0;
            foreach (var stem in stems)
            {
                var found = pattern.Match(stem);
                if (found.Success && int.TryParse(found.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    highest = Math.Max(highest, number);
                    width = Math.Max(width, found.Groups["number"].Value.Length);
                }
            }

            return (highest + 1, width == 0 ? DefaultNumberWidth : width);
        }

        /// <summary>
        /// The first part of a folder path Jellyfin would skip as a film's extras.
        /// </summary>
        /// <param name="folder">The folder, relative to the podcast's own, tokens and all.</param>
        /// <returns>The part as written, or null when Jellyfin skips none of it.</returns>
        internal static string? SkippedFolder(string folder)
        {
            return AnyBracesPattern().Replace(folder, "1")
                .Split('/', '\\')
                .Select(part => part.Trim())
                .FirstOrDefault(part => _extrasFolderNames.Contains(part));
        }

        private static string SkippedFolderSentence(string part)
        {
            return "Jellyfin skips a folder called \"" + part + "\" and everything in it, so its episodes would never show; pick another name.";
        }

        private static bool Asks(PodcastRoute route, string token)
        {
            return (route.Folder?.Contains(token, StringComparison.OrdinalIgnoreCase) ?? false)
                || (route.Name?.Contains(token, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        private static string? Resolve(string root, string folder, int? season, int? episode)
        {
            var rendered = Render(folder, null, null, null, season, episode).Trim();
            if (rendered == PodcastFolder)
            {
                return root;
            }

            var target = Path.GetFullPath(Path.Combine(root, rendered));
            return IsInside(target, root) ? target : null;
        }

        private static string Render(string template, PodcastFeedEpisode entry, Match? titleMatch, string? number, int? season)
        {
            return Render(template, entry.Title, titleMatch, number, season, entry.EpisodeNumber);
        }

        private static string Render(string template, string? title, Match? titleMatch, string? number, int? season, int? episode)
        {
            return TokenPattern().Replace(template, token =>
            {
                var name = token.Groups["name"].Value;
                var width = token.Groups["width"].Success ? int.Parse(token.Groups["width"].Value, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
                if (string.Equals(name, "title", StringComparison.OrdinalIgnoreCase))
                {
                    return title?.Trim() ?? string.Empty;
                }

                if (string.Equals(name, "number", StringComparison.OrdinalIgnoreCase))
                {
                    return number ?? string.Empty;
                }

                if (string.Equals(name, "season", StringComparison.OrdinalIgnoreCase))
                {
                    return Padded(season, width);
                }

                if (string.Equals(name, "episode", StringComparison.OrdinalIgnoreCase))
                {
                    return Padded(episode, width);
                }

                var group = int.Parse(name, NumberStyles.None, CultureInfo.InvariantCulture);
                var value = titleMatch is not null && group < titleMatch.Groups.Count ? titleMatch.Groups[group].Value.Trim() : string.Empty;
                return width > 0 && value.Length > 0 && value.All(char.IsAsciiDigit) ? value.PadLeft(width, '0') : value;
            });
        }

        private static string Padded(int? value, int width)
        {
            return value is { } known ? known.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0') : string.Empty;
        }

        private static Regex? Compile(string? pattern, string what)
        {
            if (pattern is null)
            {
                return null;
            }

            try
            {
                return new Regex(pattern, Options, _matchTimeout);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException(what + " does not read as a pattern: " + ex.Message, nameof(pattern), ex);
            }
        }

        private static void CheckFolder(string folder, string where)
        {
            if (folder.Trim() == PodcastFolder)
            {
                return;
            }

            foreach (Match token in AnyBracesPattern().Matches(folder))
            {
                var (name, width) = Split(token.Groups["name"].Value);
                if (!IsNumberedToken(name) || (width is not null && !IsWidth(width)))
                {
                    throw new ArgumentException(where + ": a folder can use {season} and {episode}, with a width as in {season:2}, not {" + token.Groups["name"].Value + "}.", nameof(folder));
                }
            }

            if (AnyBracesPattern().Replace(folder, "1").AsSpan().IndexOfAny(_notInAFolderPath) >= 0)
            {
                throw new ArgumentException(where + ": the folder's name holds a character a folder name cannot.", nameof(folder));
            }

            if (SkippedFolder(folder) is { } skipped)
            {
                throw new ArgumentException(where + ": " + SkippedFolderSentence(skipped), nameof(folder));
            }
        }

        private static void CheckTemplate(string? template, Regex? title, string where)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                return;
            }

            var number = template.IndexOf(NumberToken, StringComparison.OrdinalIgnoreCase);
            if (number >= 0 && template[..number].Contains('{', StringComparison.Ordinal))
            {
                throw new ArgumentException(where + ": {number} has to come before {title} and the title's groups, so the words before it can be found in the folder's names.", nameof(template));
            }

            var groups = title is null ? 0 : title.GetGroupNumbers().Length - 1;
            foreach (Match token in AnyBracesPattern().Matches(template))
            {
                var raw = token.Groups["name"].Value;
                var (name, width) = Split(raw);
                var isGroup = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var group);
                if (width is not null && (!IsWidth(width) || !(isGroup || IsNumberedToken(name))))
                {
                    throw new ArgumentException(where + ": only {season}, {episode} and the title pattern's groups take a width, from 1 to 4, as in {episode:2}; not {" + raw + "}.", nameof(template));
                }

                if (string.Equals(name, "title", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "number", StringComparison.OrdinalIgnoreCase)
                    || IsNumberedToken(name))
                {
                    continue;
                }

                if (!isGroup || group < 1 || group > groups)
                {
                    throw new ArgumentException(where + ": the name can use {title}, {number}, {season}, {episode} and the title pattern's groups {1} to {" + groups.ToString(CultureInfo.InvariantCulture) + "}, not {" + raw + "}.", nameof(template));
                }
            }

            var words = AnyBracesPattern().Replace(template, string.Empty);
            if (words.AsSpan().IndexOfAny(_notInAFileName) >= 0)
            {
                throw new ArgumentException(where + ": the name's own words hold a character a file name cannot.", nameof(template));
            }
        }

        private static (string Name, string? Width) Split(string token)
        {
            var colon = token.IndexOf(':', StringComparison.Ordinal);
            return colon < 0 ? (token, null) : (token[..colon], token[(colon + 1)..]);
        }

        private static bool IsNumberedToken(string name)
        {
            return string.Equals(name, "season", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "episode", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsWidth(string width)
        {
            return width.Length == 1 && width[0] is >= '1' and <= '4';
        }

        private static bool IsFolderInside(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder))
            {
                return false;
            }

            if (folder.Trim() == PodcastFolder)
            {
                return true;
            }

            return folder.Split('/', '\\').All(part => part.Length > 0 && part != "." && part != "..");
        }

        private static bool IsInside(string folder, string root)
        {
            var withSeparator = root.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) ? root : root + Path.DirectorySeparatorChar;
            return folder.StartsWith(withSeparator, StringComparison.Ordinal);
        }

        [GeneratedRegex(@"\{(?<name>title|number|season|episode|[0-9]+)(?::(?<width>[1-4]))?\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex TokenPattern();

        [GeneratedRegex(@"\{(?<name>[^{}]*)\}", RegexOptions.CultureInvariant)]
        private static partial Regex AnyBracesPattern();

        [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
        private static partial Regex WhitespacePattern();
    }
}

using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One pass over a podcast as <see cref="PodcastFetchPlanner"/> works it out.
    /// </summary>
    public sealed class PodcastFetchPlanResult
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastFetchPlanResult"/> class.
        /// </summary>
        /// <param name="decision">What the pass fetches.</param>
        /// <param name="places">Where each entry a route or a placement settles goes.</param>
        /// <param name="style">How files no route names are named.</param>
        /// <param name="sources">The entries the pass chose among.</param>
        /// <param name="excluded">The entries the routes keep out.</param>
        /// <param name="seasons">The season each entry is filed under; null to take each entry's own.</param>
        public PodcastFetchPlanResult(
            PodcastFetchDecision decision,
            IReadOnlyDictionary<PodcastFeedEpisode, PodcastFilingPlace> places,
            PodcastFileNameStyle style,
            PodcastSources sources,
            IReadOnlyCollection<PodcastFeedEpisode> excluded,
            IReadOnlyDictionary<PodcastFeedEpisode, int?>? seasons = null)
        {
            Decision = decision;
            Places = places;
            Style = style;
            Sources = sources;
            Excluded = excluded;
            Seasons = seasons;
        }

        /// <summary>
        /// Gets the entries the routes keep out, which no pass fetches unasked.
        /// </summary>
        public IReadOnlyCollection<PodcastFeedEpisode> Excluded { get; }

        /// <summary>
        /// Gets the season each entry is filed under, or null when each entry's own is taken.
        /// </summary>
        public IReadOnlyDictionary<PodcastFeedEpisode, int?>? Seasons { get; }

        /// <summary>
        /// Gets what the pass fetches.
        /// </summary>
        public PodcastFetchDecision Decision { get; }

        /// <summary>
        /// Gets where each entry a route or a placement settles goes; an entry not here goes into the podcast's own folder.
        /// </summary>
        public IReadOnlyDictionary<PodcastFeedEpisode, PodcastFilingPlace> Places { get; }

        /// <summary>
        /// Gets how files no route names are named, learned from the folder's own.
        /// </summary>
        public PodcastFileNameStyle Style { get; }

        /// <summary>
        /// Gets the entries the pass chose among.
        /// </summary>
        public PodcastSources Sources { get; }

        /// <summary>
        /// Every entry the feeds list, as a listener choosing among them sees it: held, kept out, coming, or there for the asking.
        /// </summary>
        /// <param name="podcastPath">The podcast's own folder.</param>
        /// <param name="routes">The podcast's routes, for where each would be filed.</param>
        /// <param name="askedByMe">Whether the listener reading the list has asked for an entry (by its id) that is still wanted; null for nobody.</param>
        /// <returns>The entries, newest first.</returns>
        public IReadOnlyList<PodcastFeedEntrySummary> Entries(string podcastPath, IReadOnlyList<PodcastRoute> routes, System.Func<string, bool>? askedByMe = null)
        {
            var root = Path.GetFullPath(podcastPath);
            var held = new HashSet<PodcastFeedEpisode>(Decision.Held, ReferenceEqualityComparer.Instance);
            var excluded = new HashSet<PodcastFeedEpisode>(Excluded, ReferenceEqualityComparer.Instance);
            var coming = new HashSet<PodcastFeedEpisode>(Decision.Entries, ReferenceEqualityComparer.Instance);
            return Sources.Entries
                .OrderByDescending(entry => entry.PublishedAt ?? System.DateTime.MinValue)
                .ThenBy(entry => entry.Title, System.StringComparer.Ordinal)
                .Select(entry =>
                {
                    var route = PodcastFiling.FirstMatch(routes, entry, Sources.LabelOf(entry), Seasons).Route;
                    var isHeld = held.Contains(entry);
                    return new PodcastFeedEntrySummary
                    {
                        Id = entry.Key,
                        Title = entry.Title,
                        PublishedAt = entry.PublishedAt,
                        RunTimeSeconds = entry.Duration is { } length ? (int)length.TotalSeconds : null,
                        Type = entry.EpisodeType,
                        Feed = Sources.LabelOf(entry),
                        Held = isHeld,
                        Excluded = excluded.Contains(entry),
                        Coming = coming.Contains(entry),
                        Folder = PodcastFiling.FolderOf(route, entry, PodcastFiling.SeasonOf(entry, Seasons), root),
                        ItemId = isHeld && Decision.Holders.TryGetValue(entry, out var holder) && holder.ItemId is { } itemId
                            ? itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture)
                            : null,
                        AskedByMe = !isHeld && entry.Key is { } key && askedByMe is not null && askedByMe(key),
                    };
                })
                .ToList();
        }

        /// <summary>
        /// The entries a listener asked to see: held or not, in one folder, kept out or not.
        /// </summary>
        /// <param name="entries">The entries, as <see cref="Entries"/> gives them.</param>
        /// <param name="held">True for held entries only, false for those not held; null for both.</param>
        /// <param name="folder">The folder, relative to the podcast's, entries must be filed in (empty for the podcast's own); null for any.</param>
        /// <param name="excluded">False to leave out the entries a rule keeps out, true for those only; null for both.</param>
        /// <returns>The entries asked for, in the same order.</returns>
        public static IReadOnlyList<PodcastFeedEntrySummary> Filter(IReadOnlyList<PodcastFeedEntrySummary> entries, bool? held, string? folder, bool? excluded)
        {
            System.ArgumentNullException.ThrowIfNull(entries);

            return entries
                .Where(entry => held is null || entry.Held == held.Value)
                .Where(entry => excluded is null || entry.Excluded == excluded.Value)
                .Where(entry => folder is null || string.Equals(entry.Folder ?? string.Empty, folder, System.StringComparison.Ordinal))
                .ToList();
        }

        /// <summary>
        /// The pass, entry by entry, as a person checking it reads it.
        /// </summary>
        /// <param name="podcastPath">The podcast's own folder.</param>
        /// <returns>Each entry fetched, in the order the pass fetches them, with its feed, folder, file name, shown name and why.</returns>
        public IReadOnlyList<PodcastPlannedEntry> Describe(string podcastPath)
        {
            var root = Path.GetFullPath(podcastPath);
            return Decision.Entries.Select(entry =>
            {
                Places.TryGetValue(entry, out var place);
                var folder = place is null ? string.Empty : Path.GetRelativePath(root, place.Folder);
                var stem = place?.Stem
                    ?? Path.GetFileNameWithoutExtension(PodcastFileNames.Name(Style, entry.Title, entry.PublishedAt, ".mp3"));
                return new PodcastPlannedEntry
                {
                    Id = entry.Key,
                    Title = entry.Title,
                    PublishedAt = entry.PublishedAt,
                    Feed = Sources.LabelOf(entry),
                    Folder = folder == "." ? string.Empty : folder,
                    FileName = stem,
                    ShownName = place?.ShownName,
                    Why = Decision.Why.TryGetValue(entry, out var why) ? why : PodcastFetchPlan.WhyNew
                };
            }).ToList();
        }
    }
}

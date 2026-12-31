using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What one pass over a podcast would fetch, how its files would be named and where each would go.
    /// </summary>
    /// <remarks>
    /// The one place a fetch and its preview get their answer from, so the preview
    /// is never a second reckoning that drifts from the first: the fetcher downloads
    /// exactly what this returns.
    /// </remarks>
    public static class PodcastFetchPlanner
    {
        /// <summary>
        /// Works out the pass.
        /// </summary>
        /// <param name="sources">The podcast's entries from all of its feeds.</param>
        /// <param name="local">The audio files the podcast's folder holds.</param>
        /// <param name="podcastName">The podcast's name.</param>
        /// <param name="podcastPath">The podcast's own folder.</param>
        /// <param name="order">How much of the back catalogue is still asked for.</param>
        /// <param name="subscribedAt">When the order was placed, or null.</param>
        /// <param name="follow">Whether new entries are wanted.</param>
        /// <param name="most">The most entries the pass may fetch.</param>
        /// <param name="keep">How many of the newest entries the podcast keeps, or 0 for all.</param>
        /// <param name="retry">The ids of entries an earlier pass could not get; null for none.</param>
        /// <param name="skip">The ids of entries given up on; null for none.</param>
        /// <param name="wanted">The entries asked for by name, with where each goes.</param>
        /// <param name="routes">The podcast's routes.</param>
        /// <param name="stemsIn">The names, without extension, of the episode files a folder holds now.</param>
        /// <param name="heldBy">For entries an administrator said a file holds under a name of its own, the library episode holding each, by entry id; null for none.</param>
        /// <param name="followFrom">When a show somebody added was ordered: nothing published before it counts as new, whatever is held; null for older orders.</param>
        /// <param name="followedTo">How far the podcast's folder has been followed, as earlier passes recorded it; null when none has.</param>
        /// <param name="overriding">The ids asked for by a keyholder, fetched even where the routes keep them out; any other id the routes keep out is not fetched for being asked for. Null for none.</param>
        /// <returns>The pass.</returns>
        public static PodcastFetchPlanResult Plan(
            PodcastSources sources,
            IReadOnlyCollection<PodcastLocalFile> local,
            string? podcastName,
            string podcastPath,
            PodcastBackfill order,
            DateTime? subscribedAt,
            bool follow,
            int most,
            int keep,
            IReadOnlySet<string>? retry,
            IReadOnlySet<string>? skip,
            IReadOnlyList<PodcastWantedEntry> wanted,
            IReadOnlyList<PodcastRoute> routes,
            Func<string, IReadOnlyCollection<string>> stemsIn,
            IReadOnlyDictionary<string, Guid>? heldBy = null,
            DateTime? followFrom = null,
            DateTime? followedTo = null,
            IReadOnlySet<string>? overriding = null)
        {
            ArgumentNullException.ThrowIfNull(sources);
            ArgumentNullException.ThrowIfNull(local);
            ArgumentNullException.ThrowIfNull(wanted);
            ArgumentNullException.ThrowIfNull(routes);

            var placements = new Dictionary<string, PodcastWantedEntry>(StringComparer.Ordinal);
            var wantedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asked in wanted)
            {
                if (asked is null || string.IsNullOrWhiteSpace(asked.Id))
                {
                    continue;
                }

                var id = asked.Id.Trim();
                wantedIds.Add(id);
                if (asked.Folder is not null || asked.Name is not null)
                {
                    placements[id] = asked;
                }
            }

            // Seasons are read across every entry the feeds list, so a stray
            // season tag on one about to be fetched is read against its neighbours.
            var seasons = PodcastFiling.Seasons(sources.Entries);
            var excluded = PodcastFiling.Excluded(routes, sources.Entries, sources.LabelOf, seasons);
            var excludedIds = excluded.Select(entry => entry.Key).Where(key => key is not null).ToHashSet(StringComparer.Ordinal);

            // An entry the routes keep out is fetched for being asked for only when a
            // keyholder asked: one asked for while a show let its trailers in waits
            // for as long as the show keeps them out.
            wantedIds.RemoveWhere(id => excludedIds.Contains(id) && !(overriding?.Contains(id) ?? false));

            // The back catalogue comes newest first, except for a podcast whose routes
            // number files as they arrive: its numbers must follow the order the
            // episodes came out, and a back catalogue can take more than one pass.
            var oldestFirst = PodcastFiling.NumbersFiles(routes);
            var decision = PodcastFetchPlan.Decide(sources.Entries, local, podcastName, order, subscribedAt, follow, most, keep, retry, skip, sources.FloorOf, wantedIds, excludedIds, heldBy, followFrom: followFrom, followedTo: followedTo, oldestFirst: oldestFirst);
            var style = PodcastFileNames.Detect(
                local.Select(file => file.Stem).ToList(),
                local.Where(file => !string.IsNullOrEmpty(file.EntryId) && !string.IsNullOrEmpty(file.Name))
                    .Select(file => (file.Name!, file.Stem))
                    .ToList());
            var places = routes.Count > 0 || placements.Count > 0
                ? PodcastFiling.Place(routes, decision.Entries, podcastPath, stemsIn, sources.LabelOf, placements, seasons)
                : new Dictionary<PodcastFeedEpisode, PodcastFilingPlace>();
            return new PodcastFetchPlanResult(decision, places, style, sources, excluded, seasons);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// What a podcast that keeps only its newest few keeps, and what it removes.
    /// </summary>
    /// <remarks>
    /// "The newest N" is one reckoning for the fetch and the removal alike: the N
    /// newest entries of the podcast's feeds that no rule keeps out. Before
    /// (2026-10-09) the fetch counted every feed entry and the removal counted the
    /// episodes in the library, so the two could disagree about the same episode.
    /// An entry a listener asked for is fetched whatever its age, and its episode
    /// stays until everyone who asked for it has played it to the end; one asked
    /// for with an API key has nobody to wait for, and stays until anyone has.
    /// Only episodes the fetcher downloaded are ever removed, and never one
    /// somebody is partway through.
    /// </remarks>
    public static class PodcastKeep
    {
        /// <summary>
        /// The newest entries a podcast keeps.
        /// </summary>
        /// <param name="entries">The podcast's entries from all of its feeds.</param>
        /// <param name="keep">How many it keeps; 0 or less for none.</param>
        /// <param name="keptOut">Whether a rule keeps an entry out (a trailer, an announcement); null for none.</param>
        /// <returns>The entries kept.</returns>
        public static HashSet<PodcastFeedEpisode> Newest(IEnumerable<PodcastFeedEpisode> entries, int keep, Func<PodcastFeedEpisode, bool>? keptOut)
        {
            ArgumentNullException.ThrowIfNull(entries);

            return entries
                .Where(entry => keptOut is null || !keptOut(entry))
                .OrderByDescending(entry => entry.PublishedAt ?? DateTime.MinValue)
                .Take(Math.Max(0, keep))
                .ToHashSet();
        }

        /// <summary>
        /// One pass's keeping: the episodes to remove, and the requests still worth remembering.
        /// </summary>
        /// <typeparam name="TEpisode">What an episode is to the caller.</typeparam>
        /// <param name="sources">The podcast's entries from all of its feeds.</param>
        /// <param name="keep">How many of the newest the podcast keeps; 0 or less to keep everything.</param>
        /// <param name="routes">The podcast's routes, whose skipping rules keep entries out of the count.</param>
        /// <param name="fetched">The ids of the entries the fetcher downloaded.</param>
        /// <param name="asks">The requests remembered so far.</param>
        /// <param name="episodes">The podcast's episodes, each with the id of the entry it is, or null.</param>
        /// <param name="partway">Whether any listener is partway through an episode.</param>
        /// <param name="finished">Whether a user has played an episode to the end; true for a user no longer on the server.</param>
        /// <param name="anyoneFinished">Whether anyone has played an episode to the end: what an ask with no asker (an API key's) waits for.</param>
        /// <returns>The episodes to remove and the requests to keep. While any feed could not be read, nothing is removed and every request is kept: an entry missing from a feed that did not answer has not left it.</returns>
        public static (IReadOnlyList<TEpisode> Remove, PodcastAsk[] Asks) Pass<TEpisode>(
            PodcastSources sources,
            int keep,
            IReadOnlyList<PodcastRoute> routes,
            IReadOnlyCollection<string> fetched,
            IReadOnlyList<PodcastAsk> asks,
            IReadOnlyList<(TEpisode Episode, string? EntryId)> episodes,
            Func<TEpisode, bool> partway,
            Func<Guid, TEpisode, bool> finished,
            Func<TEpisode, bool> anyoneFinished)
        {
            ArgumentNullException.ThrowIfNull(sources);
            ArgumentNullException.ThrowIfNull(routes);
            ArgumentNullException.ThrowIfNull(fetched);
            ArgumentNullException.ThrowIfNull(asks);
            ArgumentNullException.ThrowIfNull(episodes);
            ArgumentNullException.ThrowIfNull(finished);
            ArgumentNullException.ThrowIfNull(anyoneFinished);

            if (!sources.AllRead)
            {
                return (Array.Empty<TEpisode>(), asks.ToArray());
            }

            var byId = ById(sources.Entries);
            string KeyOf(string id) => byId.TryGetValue(id.Trim(), out var entry) && entry.Key is { } key ? key : id.Trim();
            var holding = new Dictionary<string, TEpisode>(StringComparer.Ordinal);
            foreach (var (episode, entryId) in episodes)
            {
                if (!string.IsNullOrWhiteSpace(entryId))
                {
                    holding.TryAdd(KeyOf(entryId), episode);
                }
            }

            // An ask with no asker is anyone's: whoever plays the episode to the end answers it.
            bool Done(Guid asker, TEpisode episode) => asker.IsEmpty() ? anyoneFinished(episode) : finished(asker, episode);
            var settled = Settle(
                asks,
                sources.Entries,
                (key, askers) => holding.TryGetValue(key, out var episode) && askers.All(asker => Done(asker, episode)));
            var askersOf = settled
                .GroupBy(ask => KeyOf(ask.EntryId), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(ask => ask.AskedBy).Distinct().ToList(), StringComparer.Ordinal);
            var keptOut = PodcastFiling.Excluded(routes, sources.Entries, sources.LabelOf, PodcastFiling.Seasons(sources.Entries)).ToHashSet();
            var remove = Removable(
                sources.Entries,
                keep,
                keptOut.Contains,
                fetched as IReadOnlySet<string> ?? new HashSet<string>(fetched, StringComparer.Ordinal),
                episodes,
                partway,
                (episode, key) => askersOf.TryGetValue(key, out var askers) && askers.Any(asker => !Done(asker, episode)));
            return (remove, settled);
        }

        /// <summary>
        /// The episodes a pass removes to keep the podcast to its newest few.
        /// </summary>
        /// <typeparam name="TEpisode">What an episode is to the caller.</typeparam>
        /// <param name="entries">The podcast's entries from all of its feeds, every feed read.</param>
        /// <param name="keep">How many of the newest it keeps; 0 or less to keep everything.</param>
        /// <param name="keptOut">Whether a rule keeps an entry out; null for none.</param>
        /// <param name="fetched">The ids of the entries the fetcher downloaded; nothing else is ever removed.</param>
        /// <param name="episodes">The podcast's episodes, each with the id of the entry it is, or null.</param>
        /// <param name="partway">Whether any listener is partway through an episode.</param>
        /// <param name="awaited">Whether somebody who asked for an entry (by its id) has not yet played the episode to the end.</param>
        /// <returns>The episodes to remove.</returns>
        public static IReadOnlyList<TEpisode> Removable<TEpisode>(
            IReadOnlyList<PodcastFeedEpisode> entries,
            int keep,
            Func<PodcastFeedEpisode, bool>? keptOut,
            IReadOnlySet<string> fetched,
            IEnumerable<(TEpisode Episode, string? EntryId)> episodes,
            Func<TEpisode, bool> partway,
            Func<TEpisode, string, bool> awaited)
        {
            ArgumentNullException.ThrowIfNull(entries);
            ArgumentNullException.ThrowIfNull(fetched);
            ArgumentNullException.ThrowIfNull(episodes);
            ArgumentNullException.ThrowIfNull(partway);
            ArgumentNullException.ThrowIfNull(awaited);

            var removable = new List<TEpisode>();
            if (keep <= 0)
            {
                return removable;
            }

            var newest = Newest(entries, keep, keptOut);
            var byId = ById(entries);
            foreach (var (episode, entryId) in episodes)
            {
                if (string.IsNullOrWhiteSpace(entryId) || !fetched.Contains(entryId.Trim()))
                {
                    continue;
                }

                var listed = byId.TryGetValue(entryId.Trim(), out var entry) ? entry : null;
                if (listed is not null && newest.Contains(listed))
                {
                    continue;
                }

                if (partway(episode) || awaited(episode, listed?.Key ?? entryId.Trim()))
                {
                    continue;
                }

                removable.Add(episode);
            }

            return removable;
        }

        /// <summary>
        /// The requests still worth remembering: for entries a feed still lists, not yet played by everyone who asked.
        /// </summary>
        /// <param name="asks">The requests remembered so far.</param>
        /// <param name="entries">The podcast's entries from all of its feeds, every feed read.</param>
        /// <param name="everyoneFinished">Whether every listener in the list has played the episode holding an entry (by its id) to the end; false while the entry has not arrived.</param>
        /// <returns>The requests to keep, one per listener and entry.</returns>
        public static PodcastAsk[] Settle(IReadOnlyList<PodcastAsk> asks, IReadOnlyList<PodcastFeedEpisode> entries, Func<string, IReadOnlyList<Guid>, bool> everyoneFinished)
        {
            ArgumentNullException.ThrowIfNull(asks);
            ArgumentNullException.ThrowIfNull(entries);
            ArgumentNullException.ThrowIfNull(everyoneFinished);

            var byId = ById(entries);
            var kept = new List<PodcastAsk>();
            foreach (var group in asks
                .Where(ask => ask is not null && !string.IsNullOrWhiteSpace(ask.EntryId) && byId.ContainsKey(ask.EntryId.Trim()))
                .GroupBy(ask => byId[ask.EntryId.Trim()].Key ?? ask.EntryId.Trim(), StringComparer.Ordinal))
            {
                var askers = group.Select(ask => ask.AskedBy).Distinct().ToList();
                if (!everyoneFinished(group.Key, askers))
                {
                    kept.AddRange(group);
                }
            }

            return kept.ToArray();
        }

        private static Dictionary<string, PodcastFeedEpisode> ById(IEnumerable<PodcastFeedEpisode> entries)
        {
            var byId = new Dictionary<string, PodcastFeedEpisode>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                foreach (var id in new[] { entry.Guid, entry.EnclosureUrl })
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        byId.TryAdd(id.Trim(), entry);
                    }
                }
            }

            return byId;
        }
    }
}

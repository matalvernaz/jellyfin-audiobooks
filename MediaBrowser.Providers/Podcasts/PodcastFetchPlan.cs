using System;
using System.Collections.Generic;
using System.Linq;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Which of a feed's entries a podcast's folder is missing and should get.
    /// </summary>
    /// <remarks>
    /// An entry is held when a file in the folder is it, by the id the library
    /// matched or by the same title matching the files' names use; never by date.
    /// A file nothing exact places may still hold one entry by the looser rule of
    /// <see cref="PodcastEpisodeMatch.FindContaining"/>, which keeps a second copy
    /// out of the folder; it never moves the cut-off below, so a loose match that
    /// is wrong costs that one entry and not the ones after it.
    /// The date only bounds what counts as new: newer than the newest entry held exactly,
    /// or, when nothing is held yet, than the moment the order was placed. What is
    /// held decides, never the order's date, so pausing and resuming a podcast can
    /// not hide the episodes that came out in between. A folder whose files match
    /// nothing in the feed has no such bound and gets nothing under a plain
    /// subscription, so a hand-made folder is never filled unasked; an order for
    /// the back catalogue is the way to fill one.
    /// The bound never goes back: each pass records how far the folder has been
    /// followed (<see cref="Advance"/>), and nothing released at or before that is
    /// new, so deleting the newest episode does not bring it back at the next pass
    /// (it did before 2026-10-09). Asking for it by name, or an order for the back
    /// catalogue, still brings it.
    /// An entry an earlier pass chose and could not get is asked for again whatever
    /// the bound says, because a failure older than a later success sits below it
    /// and would otherwise never be asked for again; one given up on is left out.
    /// A pass takes what somebody asked for first, then what is new, oldest first,
    /// then what earlier passes could not get, then the back catalogue, newest first
    /// unless the podcast's routes number files as they arrive; at most so many, the
    /// rest at the next pass.
    /// </remarks>
    public static class PodcastFetchPlan
    {
        /// <summary>
        /// Why an entry is fetched: it came out after the newest one held.
        /// </summary>
        public const string WhyNew = "new";

        /// <summary>
        /// Why an entry is fetched: somebody asked for it by name.
        /// </summary>
        public const string WhyAskedFor = "asked for";

        /// <summary>
        /// Why an entry is fetched: an earlier pass chose it and could not get it.
        /// </summary>
        public const string WhyTriedAgain = "tried again";

        /// <summary>
        /// Why an entry is fetched: an order for the back catalogue takes it.
        /// </summary>
        public const string WhyBackCatalogue = "back catalogue";

        /// <summary>
        /// Decides what to fetch.
        /// </summary>
        /// <param name="entries">The feed's entries.</param>
        /// <param name="local">The audio files the folder holds.</param>
        /// <param name="podcastName">The podcast's name, taken off titles before they are compared.</param>
        /// <param name="backfill">How much of the back catalogue is still asked for.</param>
        /// <param name="subscribedAt">When the order was placed, or null.</param>
        /// <param name="follow">Whether entries newer than what is held are wanted.</param>
        /// <param name="most">The most entries one pass may fetch.</param>
        /// <param name="keep">How many of the newest entries the podcast keeps (counted over the entries no rule keeps out, as <see cref="PodcastKeep"/> counts them), or 0 for all; nothing older than those is fetched only to be removed again, unless somebody asked for it.</param>
        /// <param name="retry">The ids (see <see cref="PodcastFeedEpisode.Key"/>) of entries an earlier pass could not get, fetched again whatever the date bound says; null for none.</param>
        /// <param name="skip">The ids of entries given up on, which no pass fetches unasked; null for none.</param>
        /// <param name="floor">For each entry, the moment before which what its feed published is not fetched unasked (a feed added to the podcast later), or null for none; null for no entry having one.</param>
        /// <param name="wanted">The ids of entries asked for by name, fetched whatever the order, the date bound, a floor, an earlier giving up or a skipping route say; null for none.</param>
        /// <param name="excluded">The ids of entries the podcast's routes keep out (trailers, announcements), which no pass fetches unasked; null for none.</param>
        /// <param name="heldBy">For entries an administrator said a file holds under a name of its own, the library episode that holds each, by entry id; null for none.</param>
        /// <param name="followFrom">When a show added by someone was ordered, below which nothing counts as new however old the newest episode held is (a serial show starts with its first episode, which must not make the rest of the back catalogue new); null for orders made before there was such a moment, which follow as they always have.</param>
        /// <param name="followedTo">How far the folder has been followed, as earlier passes recorded it (<see cref="Advance"/>); nothing released at or before it is new. Null when no pass has recorded it.</param>
        /// <param name="oldestFirst">Whether the back catalogue comes oldest first (a podcast whose routes number files as they arrive) rather than newest first.</param>
        /// <returns>The decision.</returns>
        public static PodcastFetchDecision Decide(
            IReadOnlyList<PodcastFeedEpisode> entries,
            IReadOnlyCollection<PodcastLocalFile> local,
            string? podcastName,
            PodcastBackfill backfill,
            DateTime? subscribedAt,
            bool follow,
            int most,
            int keep = 0,
            IReadOnlySet<string>? retry = null,
            IReadOnlySet<string>? skip = null,
            Func<PodcastFeedEpisode, DateTime?>? floor = null,
            IReadOnlySet<string>? wanted = null,
            IReadOnlySet<string>? excluded = null,
            IReadOnlyDictionary<string, Guid>? heldBy = null,
            DateTime? followFrom = null,
            DateTime? followedTo = null,
            bool oldestFirst = false)
        {
            ArgumentNullException.ThrowIfNull(entries);
            ArgumentNullException.ThrowIfNull(local);
            ArgumentNullException.ThrowIfNull(backfill);

            var (exact, present, holders) = Held(entries, local, podcastName, heldBy);
            var newestHeld = NewestOf(exact);
            var asked = wanted is { Count: > 0 };
            if (!follow && backfill.Kind == PodcastBackfillKind.None && !asked)
            {
                return new PodcastFetchDecision(Array.Empty<PodcastFeedEpisode>(), present.Count, "This podcast is not followed.", null, present, holders, newestHeld);
            }

            var fetchable = entries
                .Where(entry => !present.Contains(entry) && !string.IsNullOrWhiteSpace(entry.EnclosureUrl))
                .ToList();

            bool KeptOut(PodcastFeedEpisode entry) => entry.Key is { } id && excluded is not null && excluded.Contains(id);

            bool Skipped(PodcastFeedEpisode entry) => KeptOut(entry) || (entry.Key is { } id && skip is not null && skip.Contains(id));

            // What a feed added later published before it was added is not fetched
            // unasked: whoever added it often holds those episodes already, under
            // names of their own.
            bool Open(PodcastFeedEpisode entry) => floor?.Invoke(entry) is not { } since || entry.PublishedAt > since;

            var open = fetchable.Where(entry => !Skipped(entry) && Open(entry)).ToList();
            var why = new Dictionary<PodcastFeedEpisode, string>(ReferenceEqualityComparer.Instance);
            void Choose(IEnumerable<PodcastFeedEpisode> picked, string reason)
            {
                foreach (var entry in picked)
                {
                    why.TryAdd(entry, reason);
                }
            }

            if (asked)
            {
                Choose(fetchable.Where(entry => entry.Key is { } id && wanted!.Contains(id)), WhyAskedFor);
            }

            // What the follow takes on its own: what came out after how far the folder
            // has been followed, and never before a show somebody added was ordered.
            // Episodes held from before the order (a serial show's first, one somebody
            // asked for) say nothing about what is new since.
            var watermark = follow ? Later(Watermark(newestHeld, subscribedAt, followedTo), followFrom) : null;
            var newer = watermark is null
                ? new List<PodcastFeedEpisode>()
                : open.Where(entry => entry.PublishedAt > watermark).ToList();

            var backCatalogue = backfill.Kind switch
            {
                PodcastBackfillKind.All => open,

                // The newest N are counted the way the keeping counts them, over
                // the entries no rule keeps out: a trailer among the newest no
                // longer costs an episode (before 2026-10-09 "latest:3" could bring 2).
                PodcastBackfillKind.Latest => PodcastKeep.Newest(entries, backfill.Count, KeptOut).Where(open.Contains).ToList(),

                // Where a serial story starts: its oldest episodes, not a trailer
                // or a bonus posted before them, and not one a route keeps out.
                PodcastBackfillKind.First => entries
                    .Where(entry => !Skipped(entry) && IsWholeEpisode(entry))
                    .OrderBy(entry => entry.PublishedAt ?? DateTime.MaxValue)
                    .ThenBy(entry => entry.SeasonNumber ?? int.MaxValue)
                    .ThenBy(entry => entry.EpisodeNumber ?? int.MaxValue)
                    .Take(backfill.Count)
                    .Where(open.Contains)
                    .ToList(),
                _ => new List<PodcastFeedEpisode>(),
            };

            // An entry both take is new, and fetched ahead of the rest, when it came
            // out after the order was placed; otherwise it is the back catalogue's.
            // While a back catalogue fetched oldest first is under way, everything
            // after the newest held is newer than it, and would pass for new.
            var inBackCatalogue = new HashSet<PodcastFeedEpisode>(backCatalogue, ReferenceEqualityComparer.Instance);
            var isNew = newer.Where(entry => !inBackCatalogue.Contains(entry) || subscribedAt is null || entry.PublishedAt > subscribedAt).ToList();
            Choose(isNew, WhyNew);
            Choose(backCatalogue, WhyBackCatalogue);

            var reason = string.Empty;
            if (follow && watermark is null && why.Count == 0)
            {
                reason = local.Count == 0
                    ? "Nothing is held yet and no order says where to start."
                    : "No file here matches the feed, so nothing counts as new; a hand-made folder is not filled unasked.";
            }

            if (retry is { Count: > 0 })
            {
                Choose(fetchable.Where(entry => entry.Key is { } id && retry.Contains(id) && !Skipped(entry)), WhyTriedAgain);
            }

            IEnumerable<PodcastFeedEpisode> chosen = why.Keys;
            if (keep > 0)
            {
                // The newest N the podcast keeps are counted the way the keeping
                // counts them, over the entries no rule keeps out; what somebody
                // asked for comes whatever their number, and is kept for them.
                var newestKept = PodcastKeep.Newest(entries, keep, KeptOut);
                chosen = chosen.Where(entry => newestKept.Contains(entry) || why[entry] == WhyAskedFor);
            }

            // A serial story's first episodes come in the order they are heard.
            var ordered = InFetchOrder(chosen, why, oldestFirst || backfill.Kind == PodcastBackfillKind.First)
                .Take(Math.Max(0, most))
                .ToList();

            if (ordered.Count == 0 && reason.Length == 0)
            {
                reason = fetchable.All(Skipped)
                    ? "Every entry the feed lists is here."
                    : followedTo is { } reached && (newestHeld is null || reached > newestHeld)
                        ? "Nothing new since the newest episode this folder has had; one deleted since is not fetched again unasked."
                        : "Nothing new since the newest episode held.";
            }

            return new PodcastFetchDecision(ordered, present.Count, reason, why, present, holders, newestHeld, isNew);
        }

        /// <summary>
        /// How far a podcast's folder has been followed after a pass: never back, and never past the moment it is recorded.
        /// </summary>
        /// <remarks>
        /// The newest entry the folder holds exactly can go (somebody deletes it), and
        /// with it the bound on what is new; this is what stays. A date in the future
        /// (a feed's typo, a time zone misread) counts only as far as now, or it would
        /// hide every episode released before it, for good.
        /// </remarks>
        /// <param name="followedTo">How far it had been followed, or null.</param>
        /// <param name="newestHeld">The release date of the newest entry the folder held exactly at the pass (<see cref="PodcastFetchDecision.NewestHeld"/>), or null.</param>
        /// <param name="fetched">The release dates of the entries the pass fetched; null for none.</param>
        /// <param name="now">The moment it is recorded.</param>
        /// <returns>How far it has been followed now.</returns>
        public static DateTime? Advance(DateTime? followedTo, DateTime? newestHeld, IEnumerable<DateTime?>? fetched, DateTime now)
        {
            var reached = followedTo;
            foreach (var date in (fetched ?? Array.Empty<DateTime?>()).Prepend(newestHeld))
            {
                if (date is not { } seen)
                {
                    continue;
                }

                var capped = seen > now ? now : seen;
                if (reached is null || capped > reached)
                {
                    reached = capped;
                }
            }

            return reached;
        }

        /// <summary>
        /// The chosen entries in the order a pass fetches them.
        /// </summary>
        /// <remarks>
        /// What somebody asked for first: they are waiting for it. Then what came out
        /// since the newest held, in the order it came out; then what earlier passes
        /// could not get; then the back catalogue, newest first, so a long one that
        /// takes many passes begins with what is likeliest to be played and never
        /// holds a new episode back. Before 2026-10-09 all of it went oldest first, so
        /// a new episode waited behind a hundred old ones a pass.
        /// </remarks>
        private static IEnumerable<PodcastFeedEpisode> InFetchOrder(IEnumerable<PodcastFeedEpisode> chosen, IReadOnlyDictionary<PodcastFeedEpisode, string> why, bool oldestFirst)
        {
            long When(PodcastFeedEpisode entry)
            {
                if (entry.PublishedAt is not { } date)
                {
                    return long.MaxValue;
                }

                return why[entry] == WhyBackCatalogue && !oldestFirst ? -date.Ticks : date.Ticks;
            }

            return chosen
                .OrderBy(entry => Rank(why[entry]))
                .ThenBy(When)
                .ThenBy(entry => entry.Title, StringComparer.Ordinal);
        }

        private static int Rank(string why)
        {
            return why switch
            {
                WhyAskedFor => 0,
                WhyNew => 1,
                WhyTriedAgain => 2,
                _ => 3,
            };
        }

        private static (HashSet<PodcastFeedEpisode> Exact, HashSet<PodcastFeedEpisode> Present, Dictionary<PodcastFeedEpisode, PodcastLocalFile> Holders) Held(
            IReadOnlyList<PodcastFeedEpisode> entries,
            IReadOnlyCollection<PodcastLocalFile> local,
            string? podcastName,
            IReadOnlyDictionary<string, Guid>? heldBy)
        {
            var matcher = new PodcastEpisodeMatch(entries, podcastName);
            var exact = new HashSet<PodcastFeedEpisode>();
            var holders = new Dictionary<PodcastFeedEpisode, PodcastLocalFile>();
            var byName = new List<PodcastLocalFile>();

            // An administrator's word first: the file holds the entry it was said
            // to, whatever its name, and takes no other by name. Like a loose hold
            // it never moves the cut-off for what is new: it says what a file is,
            // not how far the feed has been followed.
            var mapped = new HashSet<PodcastFeedEpisode>();
            var saidFor = new Dictionary<Guid, List<PodcastFeedEpisode>>();
            foreach (var (entryId, itemId) in heldBy ?? new Dictionary<string, Guid>())
            {
                if (matcher.ById(entryId) is { } entry)
                {
                    if (!saidFor.TryGetValue(itemId, out var list))
                    {
                        list = new List<PodcastFeedEpisode>();
                        saidFor[itemId] = list;
                    }

                    list.Add(entry);
                }
            }

            // Ids next, all of them, so a file the library matched holds its
            // entry before any file is placed by name and could take it.
            foreach (var file in local)
            {
                if (file.ItemId is { } itemId && saidFor.TryGetValue(itemId, out var said))
                {
                    foreach (var entry in said)
                    {
                        mapped.Add(entry);
                        holders.TryAdd(entry, file);
                    }

                    continue;
                }

                var hit = matcher.ById(file.EntryId);
                if (hit is null)
                {
                    byName.Add(file);
                }
                else
                {
                    exact.Add(hit);
                    holders.TryAdd(hit, file);
                }
            }

            // Then by name, twice: the second time, a title two entries share
            // may have one entry left once the other file took the other.
            var unplaced = byName;
            for (var round = 0; round < 2 && unplaced.Count > 0; round++)
            {
                var still = new List<PodcastLocalFile>();
                foreach (var file in unplaced)
                {
                    var hit = matcher.Find(file.Stem, file.Name, entry => exact.Contains(entry) || mapped.Contains(entry));
                    if (hit is null)
                    {
                        still.Add(file);
                    }
                    else
                    {
                        exact.Add(hit);
                        holders.TryAdd(hit, file);
                    }
                }

                unplaced = still;
            }

            // After every exact placement, so a file cannot take an entry another
            // file already is.
            var present = new HashSet<PodcastFeedEpisode>(exact);
            present.UnionWith(mapped);
            foreach (var file in unplaced)
            {
                var hit = matcher.FindContaining(file.Stem, file.Name, file.RunTime, present);
                if (hit is not null)
                {
                    present.Add(hit);
                    holders.TryAdd(hit, file);
                }
            }

            return (exact, present, holders);
        }

        private static bool IsWholeEpisode(PodcastFeedEpisode entry)
        {
            return string.IsNullOrEmpty(entry.EpisodeType) || string.Equals(entry.EpisodeType, "full", StringComparison.OrdinalIgnoreCase);
        }

        private static DateTime? NewestOf(HashSet<PodcastFeedEpisode> held)
        {
            DateTime? newestHeld = null;
            foreach (var entry in held)
            {
                if (entry.PublishedAt.HasValue && (newestHeld is null || entry.PublishedAt > newestHeld))
                {
                    newestHeld = entry.PublishedAt;
                }
            }

            return newestHeld;
        }

        /// <summary>
        /// What an entry must be released after to be new.
        /// </summary>
        /// <remarks>
        /// The newest held, or how far the folder had been followed when that is
        /// later: what was deleted is no gap to fill. With nothing held, the order's
        /// date counts as well, so a podcast ordered afresh starts from then; with
        /// something held it never does, so pausing and resuming hides nothing.
        /// </remarks>
        private static DateTime? Watermark(DateTime? newestHeld, DateTime? subscribedAt, DateTime? followedTo)
        {
            return newestHeld is null ? Later(followedTo, subscribedAt) : Later(newestHeld, followedTo);
        }

        private static DateTime? Later(DateTime? a, DateTime? b)
        {
            if (a is null)
            {
                return b;
            }

            return b is null || a >= b ? a : b;
        }
    }
}
